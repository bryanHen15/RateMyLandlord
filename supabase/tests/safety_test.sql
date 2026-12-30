-- Posting rules, content filter, moderation, disputes, replies and account deletion, with made-up rows in an
-- empty throwaway Postgres. Never run this against the real project. Run it with supabase/tests/run.sh.
\set ON_ERROR_STOP on

-- A writer, a reader, a moderator and a busy account.
insert into auth.users values ('00000000-0000-0000-0000-00000000000a'), ('00000000-0000-0000-0000-00000000000b'),
    ('00000000-0000-0000-0000-00000000000c'), ('00000000-0000-0000-0000-00000000000d');
insert into moderators values ('00000000-0000-0000-0000-00000000000c');

-- Building keys agree with the app on every shared case.
create temp table address_cases (expected text, address text);
\copy address_cases from 'address_cases.tsv'
do $$
declare bad text;
begin
    select string_agg(format('%s -> %s (app: %s)', address, address_key(address), expected), E'\n') into bad
    from address_cases where address_key(address) <> expected;
    assert bad is null, E'keys disagree:\n' || bad;
    assert (select count(*) from address_cases) >= 30, 'the cases did not load';
end $$;

-- The database refuses every address the app would take something off, and accepts what the app keeps.
create temp table unit_cases (kept text, typed text);
\copy unit_cases from 'unit_cases.tsv'
do $$
declare
    c record;
    problem text := '';
begin
    for c in select * from unit_cases loop
        begin
            insert into properties (address_key, address, landlord) values ('unit case', c.kept, 'Acme');
            delete from properties where address_key = 'unit case';
        exception when check_violation then problem := problem || E'\nrefused but fine: ' || c.kept;
        end;
        continue when c.typed = c.kept;
        begin
            insert into properties (address_key, address, landlord) values ('unit case', c.typed, 'Acme');
            delete from properties where address_key = 'unit case';
            problem := problem || E'\naccepted with unit details: ' || c.typed;
        exception when check_violation then null;
        end;
    end loop;
    assert problem = '', 'unit cases:' || problem;
    assert (select count(*) from unit_cases) >= 30, 'the cases did not load';
end $$;

-- A range of house numbers is fine; a phone number passed off as one is not.
do $$
begin
    begin
        insert into properties (address_key, address, landlord) values ('unit case', '555-0142 Main St', 'Acme');
        assert false, 'a phone number was accepted as an address';
    exception when check_violation then null;
    end;
end $$;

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
-- Save a review the way the app does.
create function test.save(p_id text, p_key text, p_more jsonb default '{}') returns void language sql as $$
    select public.save_review(initcap(p_key), 'X LLC', jsonb_build_object('id', p_id, 'property_key', p_key,
        'maintenance', 4, 'communication', 4, 'habitability', 4, 'lease_fairness', 4,
        'tenancy_status', 'Former tenant') || p_more)
$$;
grant usage on schema test to authenticated, anon;
create view moderation_queue_ids as select id from disputes;
grant select on moderation_queue_ids to authenticated;

set role authenticated;

-- No review without accepting the rules.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
select test.fails($q$select test.save('20000000-0000-0000-0000-000000000001', '1 a street')$q$, '42501');
insert into rule_acceptances (version) values (1) on conflict (user_id, version) do nothing;
insert into rule_acceptances (version) values (1) on conflict (user_id, version) do nothing;

-- The filter applies to new reviews, edits, tags and building names.
select test.fails($q$select test.save('20000000-0000-0000-0000-000000000001', '1 a street', '{"cons": "call 718-555-0142"}')$q$, '23514');
select test.fails($q$select test.save('20000000-0000-0000-0000-000000000001', '1 a street', '{"tags": ["a@b.com"]}')$q$, '23514');
select test.fails($q$select save_review('9 Z St', 'call 718-555-0142', '{"id": "20000000-0000-0000-0000-000000000009",
    "property_key": "9 z st", "maintenance": 1, "communication": 1, "habitability": 1, "lease_fairness": 1}')$q$, '23514');
select test.save('20000000-0000-0000-0000-000000000001', '1 a street', '{"pros": "Quick repairs."}');
select test.fails($q$select test.save('20000000-0000-0000-0000-000000000001', '1 a street', '{"pros": "see www.example.com"}')$q$, '23514');

-- Unpublished reviews can't be disputed; only moderators can moderate.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
select test.fails($q$insert into disputes (review_id, role, reason)
    values ('20000000-0000-0000-0000-000000000001', 'other', 'This never happened.')$q$, '42501');
select test.fails($q$select moderate_review('20000000-0000-0000-0000-000000000001', 'hide', 'x')$q$, '42501');
select test.fails($q$select * from moderation_queue()$q$, '42501');
do $$ begin assert not is_moderator(); end $$;
select test.fails($q$select post_reply('20000000-0000-0000-0000-000000000001', 'hi', 'x')$q$, '42501');
reset role;
update reviews set publish_at = now() - interval '1 minute';
set role authenticated;

-- A verified badge goes when the author edits the text, and an edit keeps the publishing time.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000c';
select moderate_review('20000000-0000-0000-0000-000000000001', 'verify', 'lease checked');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
select test.save('20000000-0000-0000-0000-000000000001', '1 a street', '{"pros": "Quick repairs, mostly."}');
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
-- The report is still open until the moderator says keep; then the queue is empty.
select moderate_review('20000000-0000-0000-0000-000000000001', 'restore', 'report checked, stays up');
do $$ begin assert (select count(*) from moderation_queue()) = 0, 'a kept review leaves the queue'; end $$;

-- The author sees the decision but not who filed; only the filer may appeal a kept review.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
do $$ begin
    assert (select count(*) from my_review_notices() where status = 'kept' and not can_appeal) = 1;
    assert (select count(*) from disputes) = 0, 'the author can''t read the dispute or who filed it';
end $$;
select test.fails($q$select appeal_dispute((select dispute_id from my_review_notices()), 'I want it back please')$q$, '42501');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
select appeal_dispute((select id from disputes), 'The dates in the review are wrong.');
select test.fails($q$select appeal_dispute((select id from disputes), 'And once more please')$q$, '42501');

-- The filer's appeal removes it; the reader no longer sees it, and the author gets an appeal too.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000c';
select decide_dispute((select open_dispute from moderation_queue()), true, 'Dates checked: the tenancy claim does not hold.');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
do $$ begin
    assert (select count(*) from public_reviews) = 0;
    assert (select status from disputes) = 'appeal_removed';
end $$;
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
do $$ begin
    assert (select is_hidden from public_reviews), 'the author sees it was hidden';
    assert (select can_appeal from my_review_notices());
end $$;
select appeal_dispute((select dispute_id from my_review_notices()), 'I have the lease with those dates.');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000c';
select decide_dispute((select open_dispute from moderation_queue()), false, 'The lease matches.');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
do $$ begin assert (select count(*) from public_reviews) = 1, 'the author''s appeal restored it'; end $$;
-- The filer has used their one appeal.
select test.fails($q$select appeal_dispute((select id from disputes), 'One more time please')$q$, '42501');

-- Company reply.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000c';
select post_reply('20000000-0000-0000-0000-000000000001', 'We fixed the boiler in May.', 'emailed from the company domain');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
do $$ begin assert (select reply from public_reviews) = 'We fixed the boiler in May.'; end $$;

reset role;
do $$ begin
    assert (select count(*) from moderation_log where action = 'hide') = 1;
    assert (select count(*) from moderation_log where action = 'restore') = 1;
    assert (select count(*) from moderation_log where action in ('dispute_keep', 'dispute_remove')) = 3;
    assert (select count(*) from moderation_log where action = 'keep') = 1;
    assert (select bool_and(moderator = '00000000-0000-0000-0000-00000000000c' and reason <> '') from moderation_log),
        'every action has who and why';
end $$;

-- "Keep" never restores a review that was hidden for another reason.
set role authenticated;
set request.jwt.sub = '00000000-0000-0000-0000-00000000000d';
insert into disputes (review_id, role, reason)
    values ('20000000-0000-0000-0000-000000000001', 'other', 'I doubt this account.');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000c';
select test.fails($q$select moderate_review('20000000-0000-0000-0000-000000000001', 'hide', 'x')$q$, '23514');
select decide_dispute((select open_dispute from moderation_queue()), true, 'names a neighbour');
do $$ begin assert (select count(*) from removed_by_moderators()) = 1; end $$;
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
do $$ begin assert (select is_hidden from public_reviews), 'hidden'; end $$;
select test.fails('select * from removed_by_moderators()', '42501');
-- A hidden review can't be reported back into the queue.
select test.fails($q$insert into review_reports (review_id, reason) values ('20000000-0000-0000-0000-000000000001', 'x')$q$, '42501');

-- "Keep" on one dispute doesn't restore a review while the appeal of its removal is still waiting.
set role authenticated;
set request.jwt.sub = '00000000-0000-0000-0000-00000000000c';
select moderate_review('20000000-0000-0000-0000-000000000001', 'restore', 'test');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
insert into disputes (review_id, role, reason) values ('20000000-0000-0000-0000-000000000001', 'other', 'First doubt here.')
    on conflict do nothing;
reset role;
update disputes set status = 'received', hid_review = false, filer_appeal = null, author_appeal = null;
set role authenticated;
set request.jwt.sub = '00000000-0000-0000-0000-00000000000c';
select decide_dispute((select min(id) from moderation_queue_ids), true, 'remove');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
select appeal_dispute((select dispute_id from my_review_notices() where can_appeal), 'Please look at this again.');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000c';
select decide_dispute((select max(id) from moderation_queue_ids), false, 'keep');
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
do $$ begin assert (select is_hidden from public_reviews), 'stays down until the appeal is decided'; end $$;

-- Deleting a removed review doesn't clear the way to post it again; a moderator's restore would.
delete from reviews where id = '20000000-0000-0000-0000-000000000001';
select test.fails($q$select test.save('20000000-0000-0000-0000-000000000002', '1 a street')$q$, '42501');

-- At most five new reviews a day, but editing still works at the limit.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000d';
insert into rule_acceptances (version) values (1);
select test.save('30000000-0000-0000-0000-00000000000' || n, n || ' k street') from generate_series(1, 5) n;
select test.fails($q$select test.save('30000000-0000-0000-0000-000000000006', '6 k street')$q$, '23514');
select test.save('30000000-0000-0000-0000-000000000001', '1 k street', '{"maintenance": 5}');

-- Deleting an account works even if a building that person added now fails the filter, and even with a
-- removed review; the log stays and names no author.
reset role;
update reviews set status = 'hidden' where id = '30000000-0000-0000-0000-000000000002';
insert into blocked_terms values ('k llc'), ('x llc');
set role authenticated;
set request.jwt.sub = '00000000-0000-0000-0000-00000000000d';
select delete_my_account();
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
select delete_my_account();
reset role;
do $$ begin
    assert not exists (select 1 from auth.users where id in
        ('00000000-0000-0000-0000-00000000000a', '00000000-0000-0000-0000-00000000000d'));
    assert not exists (select 1 from reviews);
    assert not exists (select 1 from review_replies);
    assert not exists (select 1 from removed_reviews), 'nothing about a deleted account is kept';
    assert (select count(*) from moderation_log) > 0;
end $$;

set role anon;
select test.fails('select delete_my_account()', '42501');
select test.fails('select * from public_properties', '42501');
select test.fails('select content_problem(''x'')', '42501');
reset role;
\echo PASS: posting safety and moderation checks
