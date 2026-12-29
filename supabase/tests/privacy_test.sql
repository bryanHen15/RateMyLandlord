-- Checks that nobody can find out who wrote a review, using made-up rows in an empty throwaway Postgres.
-- Never run this against the real project. Run it with supabase/tests/run.sh.
\set ON_ERROR_STOP on

insert into auth.users values ('00000000-0000-0000-0000-00000000000a'), ('00000000-0000-0000-0000-00000000000b');

create schema test;
create function test.denied(q text) returns void language plpgsql as $$
begin
    begin
        execute q;
    exception when insufficient_privilege then
        return;
    end;
    raise exception 'should have been denied: %', q;
end $$;
-- Save a review the way the app does.
create function test.save(p_id text, p_key text, p_more jsonb default '{}') returns void language sql as $$
    select public.save_review(initcap(p_key), 'X LLC', jsonb_build_object('id', p_id, 'property_key', p_key,
        'maintenance', 1, 'communication', 1, 'habitability', 1, 'lease_fairness', 1) || p_more)
$$;
grant usage on schema test to authenticated, anon;

set role authenticated;

-- Renter A reviews two buildings, then edits one.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
insert into rule_acceptances (version) values (1);
select test.save('10000000-0000-0000-0000-000000000001', '1 a street', '{"pros": "first", "proof_type": "Lease"}');
select test.save('10000000-0000-0000-0000-000000000002', '2 b street', '{"pros": "second"}');
select test.save('10000000-0000-0000-0000-000000000001', '1 a street', '{"pros": "edited", "maintenance": 2}');
-- An edit can't move a review, whatever address is sent with it.
select test.save('10000000-0000-0000-0000-000000000001', '2 b street', '{"pros": "edited", "maintenance": 2}');
do $$ begin assert (select property_key from reviews where id = '10000000-0000-0000-0000-000000000001') = '1 a street'; end $$;

-- The app can't write the tables directly: conflicts and errors would say what is already there.
select test.denied($q$insert into properties (address_key, address, landlord) values ('1 a street', 'x', 'y')$q$);
select test.denied($q$insert into reviews (id, property_key, maintenance, communication, habitability, lease_fairness)
    values (gen_random_uuid(), '1 a street', 1, 1, 1, 1)$q$);
select test.denied('update reviews set pros = ''x''');

reset role;
do $$ begin
    begin
        update reviews set property_key = '2 b street' where property_key = '1 a street';
    exception when check_violation then return;
    end;
    raise exception 'a review must stay with its building';
end $$;
set role authenticated;

-- Until the publishing delay has passed, only A sees the reviews or the buildings.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
do $$ begin
    assert (select count(*) from public_reviews) = 0, 'B must not see reviews before they are published';
    assert (select count(*) from public_properties) = 0, 'a new building must not give a new review away';
end $$;
-- Even after B reviews the same address, nothing shows whether someone else got there first.
insert into rule_acceptances (version) values (1);
select test.save('10000000-0000-0000-0000-00000000000b', '1 a street');
do $$ begin assert (select count(*) from public_properties) = 0, 'B learns nothing from saving'; end $$;
delete from reviews where id = '10000000-0000-0000-0000-00000000000b';
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
do $$ begin
    assert (select count(*) from public_reviews where is_mine and is_waiting) = 2, 'A sees both, marked waiting';
end $$;
reset role;
do $$ begin
    assert (select bool_and(publish_at between now() + interval '2 hours' and now() + interval '48 hours') from reviews),
        'publishing is delayed 2 to 48 hours';
    assert (select count(distinct publish_at) from reviews) = 2, 'reviews uploaded together publish at different times';
end $$;
update reviews set publish_at = now() - interval '1 minute';
set role authenticated;

-- Renter B can read both reviews but can't tell that one person wrote them, or change them.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
do $$
begin
    assert (select count(*) from public_reviews) = 2, 'B should see both reviews';
    assert (select bool_and(not is_mine) from public_reviews), 'neither review is B''s';
    assert (select pros from public_reviews where property_key = '1 a street') = 'edited', 'the edit should be saved';
    assert (select bool_and(created_month = date_trunc('month', created_month)) from public_reviews), 'dates are months only';
    assert (select count(proof_type) from public_reviews) = 0, 'proof type is private';
    assert (select count(*) from reviews) = 0, 'the table shows only your own rows';
    assert not exists (select 1 from information_schema.columns
        where table_name = 'public_reviews' and column_name in ('author_id', 'created_at', 'updated_at')), 'no author or exact time';
end $$;
select test.denied('select author_id from reviews');
select test.denied('select created_by from properties');
select test.denied('select address_key from properties');
select test.denied('select author_appeal from disputes');
select test.denied('select filer_appeal from disputes');
select test.denied('select * from removed_reviews');
select test.denied('select content_problem(''x'')');
select test.denied('select * from moderation_log');
select test.denied('select * from moderators');
select test.denied('select * from blocked_terms');
select test.denied('select created_at from properties');
select test.denied('select * from review_reports');
select test.denied('update reviews set status = ''hidden''');
select test.denied('update reviews set verification = ''Verified''');
select test.denied($q$select test.save('10000000-0000-0000-0000-000000000001', '1 a street', '{"pros": "hacked"}')$q$);
delete from reviews where id = '10000000-0000-0000-0000-000000000001';
insert into review_reports (review_id, reason) values ('10000000-0000-0000-0000-000000000001', 'Spam');

-- A moderator hides one: B stops seeing it, A still does.
reset role;
do $$ begin assert (select pros from reviews where id = '10000000-0000-0000-0000-000000000001') = 'edited', 'B must not change A''s review'; end $$;
update reviews set status = 'hidden' where id = '10000000-0000-0000-0000-000000000001';
set role authenticated;
do $$ begin assert (select count(*) from public_reviews) = 1, 'hidden review should disappear for B'; end $$;
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
do $$ begin assert (select count(*) from public_reviews where is_mine) = 2, 'A still sees both'; end $$;
delete from reviews where id = '10000000-0000-0000-0000-000000000002';
do $$ begin assert (select count(*) from public_reviews) = 1, 'A can delete A''s own review'; end $$;

-- Deleting an account removes its reviews but keeps the buildings.
reset role;
delete from auth.users where id = '00000000-0000-0000-0000-00000000000a';
do $$ begin
    assert (select count(*) from reviews) = 0, 'reviews go with the account';
    assert (select count(*) from properties) = 2, 'buildings stay';
end $$;

set role anon;
select test.denied('select * from public_reviews');
reset role;
\echo PASS: reviewer privacy checks
