-- Ways one account could break, flood or take over the shared data, with made-up rows in an empty throwaway
-- Postgres. Never run this against the real project. Run it with supabase/tests/run.sh.
\set ON_ERROR_STOP on

insert into auth.users select ('00000000-0000-0000-0000-0000000000' || lpad(n::text, 2, '0'))::uuid from generate_series(1, 12) n;
insert into moderators values ('00000000-0000-0000-0000-000000000012');

create schema test;
create function test.fails(q text, expected text) returns void language plpgsql as $$
begin
    begin
        execute q;
    exception when others then
        if sqlstate = expected then return; end if;
        raise exception 'wrong error % (%) for: %', sqlstate, sqlerrm, q;
    end;
    raise exception 'should have failed: %', q;
end $$;
create function test.id(n int) returns text language sql as $$ select '40000000-0000-0000-0000-' || lpad(n::text, 12, '0') $$;
create function test.save(n int, p_address text, p_more jsonb default '{}', p_landlord text default 'Acme LLC') returns void language sql as $$
    select public.save_review(p_address, p_landlord, jsonb_build_object('id', test.id(n), 'property_key', 'whatever the app says',
        'maintenance', 4, 'communication', 4, 'habitability', 4, 'lease_fairness', 4, 'tenancy_status', 'Former tenant') || p_more)
$$;
create function test.as_user(n int) returns void language sql as $$
    select set_config('request.jwt.sub', '00000000-0000-0000-0000-0000000000' || lpad(n::text, 2, '0'), false);
$$;
create function test.publish() returns void language sql security definer as $$
    update public.reviews set publish_at = now() - interval '1 minute'
$$;
grant usage on schema test to authenticated, anon;

set role authenticated;
select test.as_user(1);
-- Only the current rules version can be accepted, so the table can't be filled with rows.
select test.fails('insert into rule_acceptances (version) values (2)', '42501');
insert into rule_acceptances (version) values (1);

-- Tags are a short, flat list: a nested one would stop every phone reading the download.
select test.fails($q$select test.save(1, '1 Elm St, Bronx', '{"tags": [["a","b"]]}')$q$, '23514');
select test.fails($q$select test.save(1, '1 Elm St, Bronx', '{"tags": ["a", null]}')$q$, '23514');
select test.fails(format($q$select test.save(1, '1 Elm St, Bronx', '{"tags": ["%s"]}')$q$, repeat('x', 601)), '23514');

-- No apartment, floor or unit beside a review, and the address has to start with a building number.
select test.fails($q$select test.save(1, '1 Elm St, 4B, Bronx')$q$, '23514');
select test.fails($q$select test.save(1, '1 Elm St, 3rd floor, Bronx')$q$, '23514');
select test.fails($q$select test.save(1, '1 Elm St Apt. No. 4B')$q$, '23514');
select test.fails($q$select test.save(1, '1 Elm St #12')$q$, '23514');
select test.fails($q$select test.save(1, '1 Elm St 4B, Bronx')$q$, '23514');
select test.fails($q$select test.save(1, 'Elm Street')$q$, '23514');
select test.fails($q$select test.save(1, '1 Elm St, 4  B')$q$, '23514');
-- A look-alike character would get its own key here but the same listing in the app.
select test.fails(format('select test.save(1, %L)', '1 Elm St' || chr(1456) || ', Bronx'), '23514');
select test.fails(format('select test.save(1, %L)', '1 Elm' || chr(160) || 'St, Bronx'), '23514');
-- Ordinary addresses that look a bit like those still work.
select test.save(1, '10 Steinway Street, Queens');
select test.save(2, '1 United Nations Plaza, Manhattan, 10017');

-- One person, one review per building, however the address is spelled.
select test.fails($q$select test.save(3, '10 STEINWAY ST., Queens, NY')$q$, '23505');
select test.fails($q$select test.save(3, '10  Steinway  Street, Queens, New York 11105')$q$, '23505');

-- Deleting a review doesn't give the day's attempt back, and a deleted id can't come back.
delete from reviews where id = test.id(1)::uuid;
select test.fails($q$select test.save(1, '10 Steinway Street, Queens')$q$, '42501');
select test.save(3, '3 Elm St, Bronx');
select test.save(4, '4 Elm St, Bronx');
select test.save(5, '5 Elm St, Bronx');
delete from reviews where id = test.id(5)::uuid;
select test.fails($q$select test.save(6, '6 Elm St, Bronx')$q$, '23514');

-- A building name set by a review that has since gone is replaced by the next one.
select test.as_user(2);
insert into rule_acceptances (version) values (1);
select test.save(20, '20 Oak Ave, Bronx', '{}', 'Squatter LLC');
delete from reviews where id = test.id(20)::uuid;
select test.as_user(3);
insert into rule_acceptances (version) values (1);
select test.save(30, '20 Oak Ave, Bronx', '{}', 'Landlord not registered');
reset role;
do $$ begin assert (select landlord from properties where address_key = '20 oak avenue bronx') = 'Landlord not registered'; end $$;
set role authenticated;
-- A later account can't rename it, even from a "not registered" placeholder.
select test.as_user(4);
insert into rule_acceptances (version) values (1);
select test.save(40, '20 Oak Ave, Bronx', '{}', 'Real Owner LLC');
select test.as_user(5);
insert into rule_acceptances (version) values (1);
select test.save(50, '20 Oak Ave, Bronx', '{}', 'Rival LLC');
reset role;
do $$ begin assert (select landlord from properties where address_key = '20 oak avenue bronx') = 'Landlord not registered'; end $$;
set role authenticated;

-- A moderator can put a wrong name right; nobody else can.
select test.fails($q$select set_landlord(test.id(40)::uuid, 'Mine LLC', 'x')$q$, '42501');
select test.as_user(12);
select test.fails($q$select set_landlord(test.id(40)::uuid, 'call 718-555-0142', 'x')$q$, '23514');
select set_landlord(test.id(40)::uuid, 'Right Company LLC', 'city registration checked');
reset role;
do $$ begin
    assert (select landlord from properties where address_key = '20 oak avenue bronx') = 'Right Company LLC';
    assert (select reason from moderation_log where action = 'set_landlord') = 'city registration checked (was: Landlord not registered)';
end $$;

-- New words can be reported and disputed again, and an old company reply says it is old.
select test.publish();
set role authenticated;
select test.as_user(6);
insert into review_reports (review_id, reason) values (test.id(40)::uuid, 'Spam');
select test.fails($q$insert into review_reports (review_id, reason) values (test.id(40)::uuid, 'Spam')$q$, '23505');
insert into disputes (review_id, role, reason) values (test.id(40)::uuid, 'other', 'This never happened.');
select test.as_user(12);
select decide_dispute((select open_dispute from moderation_queue()), false, 'fine as written');
select post_reply(test.id(40)::uuid, 'We fixed it.', 'company email');
select test.as_user(4);
select test.save(40, '20 Oak Ave, Bronx', '{"cons": "Completely different words."}');
do $$ begin
    assert (select reply from public_reviews where is_mine) = 'Written before this review was edited: We fixed it.';
end $$;
select test.as_user(6);
insert into review_reports (review_id, reason) values (test.id(40)::uuid, 'Spam');
insert into disputes (review_id, role, reason) values (test.id(40)::uuid, 'other', 'The new words are wrong too.');

-- One account can't bury the moderators.
reset role;
insert into reviews (id, property_key, author_id, maintenance, communication, habitability, lease_fairness, publish_at)
    select test.id(100 + n)::uuid, '20 oak avenue bronx', ('00000000-0000-0000-0000-0000000000' || lpad(n::text, 2, '0'))::uuid,
        3, 3, 3, 3, now() from generate_series(7, 11) n;
select test.publish();
set role authenticated;
select test.as_user(7);
insert into disputes (review_id, role, reason)
    select test.id(100 + n)::uuid, 'other', 'Ten characters at least.' from generate_series(8, 11) n;
insert into disputes (review_id, role, reason) values (test.id(30)::uuid, 'other', 'Ten characters at least.');
select test.fails($q$insert into disputes (review_id, role, reason) values (test.id(50)::uuid, 'other', 'Ten characters at least.')$q$, '23514');

-- None of the bookkeeping tables are open to the app.
select test.fails('select * from post_log', '42501');
select test.fails('select * from deleted_review_ids', '42501');
select test.fails($q$select address_key('1 a st')$q$, '42501');
reset role;
-- A moderator can stop an abusive account without learning who it is; nobody else can.
set role authenticated;
select test.as_user(11);
insert into rule_acceptances (version) values (1);
select test.save(60, '60 Pine St, Bronx');
reset role;
select test.publish();
set role authenticated;
select test.as_user(1);
select test.fails($q$select set_author_block(test.id(60)::uuid, true, 'x')$q$, '42501');
select test.fails($q$select * from blocked_authors$q$, '42501');
select test.as_user(12);
select test.fails($q$select set_author_block(test.id(60)::uuid, true, '')$q$, '23514');
select set_author_block(test.id(60)::uuid, true, 'spam');
select test.as_user(11);
select test.fails($q$select test.save(61, '61 Pine St, Bronx')$q$, '42501');
select test.fails($q$select test.save(60, '60 Pine St, Bronx', '{"pros": "changed"}')$q$, '42501');
select test.fails($q$insert into review_reports (review_id, reason) values (test.id(40)::uuid, 'Spam')$q$, '42501');
delete from reviews where id = test.id(60)::uuid;   -- taking your own words down is still allowed
select test.as_user(12);
reset role;
do $$ begin assert (select count(*) from moderation_log where action = 'block_writer') = 1; end $$;

-- Deleting a removed review doesn't put its writer out of reach.
set role authenticated;
select test.as_user(10);
insert into rule_acceptances (version) values (1);
select test.save(70, '70 Pine St, Bronx');
select test.as_user(12);
select moderate_review(test.id(70)::uuid, 'hide', 'abuse');
select test.as_user(10);
delete from reviews where id = test.id(70)::uuid;
select test.as_user(12);
do $$ begin
    assert (select deleted and pros = '' from removed_by_moderators() where review_id = test.id(70)::uuid),
        'a removed review its writer deleted is still listed, without its words';
end $$;
select set_author_block(test.id(70)::uuid, true, 'abuse');
select test.as_user(10);
select test.fails($q$select test.save(71, '71 Pine St, Bronx')$q$, '42501');
reset role;

\echo PASS: flooding and take-over checks
