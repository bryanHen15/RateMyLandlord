-- Posting rules, content filter, moderation, disputes, replies and account deletion, with made-up rows in an
-- empty throwaway Postgres. Never run this against the real project. Run it with supabase/tests/run.sh.
\set ON_ERROR_STOP on

-- A writer, a reader, a moderator and a busy account.
insert into auth.users values ('00000000-0000-0000-0000-00000000000a'), ('00000000-0000-0000-0000-00000000000b'),
    ('00000000-0000-0000-0000-00000000000c'), ('00000000-0000-0000-0000-00000000000d');
insert into moderators values ('00000000-0000-0000-0000-00000000000c');

-- The filter agrees with the app on every shared case.
create temp table cases (expected text, body text);
\copy cases from 'content_cases.tsv'
do $$
declare bad text;
begin
    select string_agg(format('%s -> %s: %s', expected, coalesce(content_problem(body), 'ok'), body), E'\n') into bad
    from cases where coalesce(content_problem(body), 'ok') <> expected;
    assert bad is null, E'filter disagrees:\n' || bad;
    assert (select count(*) from cases) >= 20, 'the cases did not load';
end $$;
insert into blocked_terms values ('zzslur');
do $$ begin assert content_problem('what a ZZSLUR') = 'banned word'; end $$;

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
grant usage on schema test to authenticated, anon;

set role authenticated;

-- No review without accepting the rules.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
insert into properties (address_key, address, landlord) values ('1 a st', '1 A St', 'X LLC');
select test.fails($q$insert into reviews (id, property_key, maintenance, communication, habitability, lease_fairness)
    values ('20000000-0000-0000-0000-000000000001', '1 a st', 1, 1, 1, 1)$q$, '42501');
insert into rule_acceptances (version) values (1) on conflict (user_id, version) do nothing;
insert into rule_acceptances (version) values (1) on conflict (user_id, version) do nothing;

-- The filter applies to new reviews, edits, tags and building names.
select test.fails($q$insert into reviews (id, property_key, maintenance, communication, habitability, lease_fairness, cons)
    values ('20000000-0000-0000-0000-000000000001', '1 a st', 1, 1, 1, 1, 'call 718-555-0142')$q$, '23514');
select test.fails($q$insert into reviews (id, property_key, maintenance, communication, habitability, lease_fairness, tags)
    values ('20000000-0000-0000-0000-000000000001', '1 a st', 1, 1, 1, 1, array['a@b.com'])$q$, '23514');
select test.fails($q$insert into properties (address_key, address, landlord) values ('9 z', '9 Z St', 'call 718-555-0142')$q$, '23514');
insert into reviews (id, property_key, maintenance, communication, habitability, lease_fairness, pros, tenancy_status)
    values ('20000000-0000-0000-0000-000000000001', '1 a st', 4, 4, 4, 4, 'Quick repairs.', 'Former tenant');
select test.fails($q$update reviews set pros = 'see www.example.com'$q$, '23514');
-- A second person can add the same building without error (the app's upsert).
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
insert into properties (address_key, address, landlord) values ('1 a st', '1 A St', 'X LLC') on conflict (address_key) do nothing;

-- Unpublished reviews can't be disputed; only moderators can moderate.
select test.fails($q$insert into disputes (review_id, role, reason)
    values ('20000000-0000-0000-0000-000000000001', 'other', 'This never happened.')$q$, '42501');
select test.fails($q$select moderate_review('20000000-0000-0000-0000-000000000001', 'hide', 'x')$q$, '42501');
select test.fails($q$select * from moderation_queue()$q$, '42501');
select test.fails($q$select post_reply('20000000-0000-0000-0000-000000000001', 'hi', 'x')$q$, '42501');
reset role;
update reviews set publish_at = now() - interval '1 minute';
set role authenticated;

-- A verified badge goes when the author edits the text, and an edit keeps the publishing time.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000c';
select moderate_review('20000000-0000-0000-0000-000000000001', 'verify', 'lease checked');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
insert into reviews (id, property_key, maintenance, communication, habitability, lease_fairness, pros, tenancy_status)
    values ('20000000-0000-0000-0000-000000000001', '1 a st', 4, 4, 4, 4, 'Quick repairs, mostly.', 'Former tenant')
    on conflict (id) do update set pros = excluded.pros;
do $$ begin
    assert (select verification from public_reviews) = 'None', 'edit removes the badge';
    assert (select not is_waiting from public_reviews), 'an edit must not restart the delay';
end $$;

-- B reports and disputes it. The moderator sees it without the author, and keeps it.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
insert into review_reports (review_id, reason) values ('20000000-0000-0000-0000-000000000001', 'Spam');
insert into disputes (review_id, role, reason)
    values ('20000000-0000-0000-0000-000000000001', 'owner_or_manager', 'This never happened.');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000c';
do $$ begin
    assert (select count(*) from moderation_queue() where reports = 1 and open_dispute is not null) = 1;
end $$;
select test.fails($q$select decide_dispute((select open_dispute from moderation_queue()), false, '')$q$, '23514');
select decide_dispute((select open_dispute from moderation_queue()), false, 'First-hand account, within the rules.');

-- The author sees the decision but not who filed; only the filer may appeal a kept review, once.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
do $$ begin
    assert (select count(*) from my_review_notices() where status = 'kept') = 1;
    assert (select count(*) from disputes) = 0, 'the author can''t read the dispute or who filed it';
end $$;
select test.fails($q$select appeal_dispute((select dispute_id from my_review_notices()), 'I want it back please')$q$, '42501');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
select appeal_dispute((select id from disputes), 'The dates in the review are wrong.');
select test.fails($q$select appeal_dispute((select id from disputes), 'And once more please')$q$, '42501');

-- The appeal removes it; the author is told and the reader no longer sees it.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000c';
select decide_dispute((select open_dispute from moderation_queue()), true, 'Dates checked: the tenancy claim does not hold.');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
do $$ begin
    assert (select count(*) from public_reviews) = 0;
    assert (select status from disputes) = 'appeal_removed';
end $$;
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
do $$ begin assert (select is_hidden from public_reviews), 'the author sees it was hidden'; end $$;

-- Restore with a company reply.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000c';
select moderate_review('20000000-0000-0000-0000-000000000001', 'restore', 'test');
select post_reply('20000000-0000-0000-0000-000000000001', 'We fixed the boiler in May.', 'emailed from the company domain');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
do $$ begin assert (select reply from public_reviews) = 'We fixed the boiler in May.'; end $$;

reset role;
do $$ begin
    assert (select count(*) from moderation_log where action = 'hide') = 1;
    assert (select count(*) from moderation_log where action = 'restore') = 1;
    assert (select count(*) from moderation_log where action in ('verify', 'reply')) = 2;
    assert (select bool_and(moderator = '00000000-0000-0000-0000-00000000000c' and reason <> '') from moderation_log),
        'every action has who and why';
end $$;

-- At most five new reviews a day, but editing still works at the limit.
set role authenticated;
set request.jwt.sub = '00000000-0000-0000-0000-00000000000d';
insert into rule_acceptances (version) values (1);
insert into properties (address_key, address, landlord)
    select 'k' || n, n || ' K St', 'K LLC' from generate_series(1, 6) n;
insert into reviews (id, property_key, maintenance, communication, habitability, lease_fairness)
    select ('30000000-0000-0000-0000-00000000000' || n)::uuid, 'k' || n, 3, 3, 3, 3 from generate_series(1, 5) n;
select test.fails($q$insert into reviews (id, property_key, maintenance, communication, habitability, lease_fairness)
    values ('30000000-0000-0000-0000-000000000006', 'k6', 3, 3, 3, 3)$q$, '23514');
insert into reviews (id, property_key, maintenance, communication, habitability, lease_fairness)
    values ('30000000-0000-0000-0000-000000000001', 'k1', 5, 5, 5, 5)
    on conflict (id) do update set maintenance = excluded.maintenance;

-- Deleting an account removes the writer's reviews; the log stays and names no author.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
select delete_my_account();
reset role;
do $$ begin
    assert not exists (select 1 from auth.users where id = '00000000-0000-0000-0000-00000000000a');
    assert not exists (select 1 from reviews where id = '20000000-0000-0000-0000-000000000001');
    assert not exists (select 1 from review_replies);
    assert (select count(*) from reviews) = 5, 'other people''s reviews stay';
    assert (select count(*) from moderation_log) = 4;
end $$;

set role anon;
select test.fails('select delete_my_account()', '42501');
select test.fails('select * from public_properties', '42501');
select test.fails('select content_problem(''x'')', '42501');
reset role;
\echo PASS: posting safety and moderation checks
