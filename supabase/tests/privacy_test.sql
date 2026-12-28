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
grant usage on schema test to authenticated, anon;

set role authenticated;

-- Renter A reviews two buildings, then edits one (the app saves with an upsert).
set request.jwt.sub = '00000000-0000-0000-0000-00000000000a';
insert into properties (address_key, address, landlord) values ('1 a st', '1 A St', 'X LLC'), ('2 b st', '2 B St', 'Y LLC');
insert into reviews (id, property_key, maintenance, communication, habitability, lease_fairness, pros, proof_type) values
    ('10000000-0000-0000-0000-000000000001', '1 a st', 1, 1, 1, 1, 'first', 'Lease'),
    ('10000000-0000-0000-0000-000000000002', '2 b st', 1, 1, 1, 1, 'second', null);
insert into reviews (id, property_key, maintenance, communication, habitability, lease_fairness, pros)
    values ('10000000-0000-0000-0000-000000000001', '1 a st', 2, 2, 2, 2, 'edited')
    on conflict (id) do update set maintenance = excluded.maintenance, pros = excluded.pros;

do $$ begin
    begin
        update reviews set property_key = '2 b st' where property_key = '1 a st';
    exception when check_violation then return;
    end;
    raise exception 'a review must stay with its building';
end $$;

-- Renter B can read both reviews but can't tell that one person wrote them, or change them.
set request.jwt.sub = '00000000-0000-0000-0000-00000000000b';
do $$
begin
    assert (select count(*) from public_reviews) = 2, 'B should see both reviews';
    assert (select bool_and(not is_mine) from public_reviews), 'neither review is B''s';
    assert (select pros from public_reviews where property_key = '1 a st') = 'edited', 'the edit should be saved';
    assert (select bool_and(created_month = date_trunc('month', created_month)) from public_reviews), 'dates are months only';
    assert (select count(proof_type) from public_reviews) = 0, 'proof type is private';
    assert (select count(*) from reviews) = 0, 'the table shows only your own rows';
    assert not exists (select 1 from information_schema.columns
        where table_name = 'public_reviews' and column_name in ('author_id', 'created_at', 'updated_at')), 'no author or exact time';
end $$;
select test.denied('select author_id from reviews');
select test.denied('select created_by from properties');
select test.denied('select created_at from properties');
select test.denied('select * from review_reports');
select test.denied('update reviews set status = ''hidden''');
select test.denied('update reviews set verification = ''Verified''');
update reviews set pros = 'hacked' where id = '10000000-0000-0000-0000-000000000001';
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
