#!/usr/bin/env bash
# Runs the database checks (*_test.sql), each in a throwaway database. Needs psql and a local Postgres (PG* variables select it).
set -euo pipefail
cd "$(dirname "$0")"
for test in *_test.sql; do
db="rml_test_$$"
createdb "$db"
trap 'dropdb "$db"' EXIT
psql -q -v ON_ERROR_STOP=1 "$db" <<'SQL'
-- Just enough of Supabase for schema.sql: its roles, auth.users, auth.uid() and its open default privileges.
do $$ begin
    if not exists (select 1 from pg_roles where rolname = 'anon') then create role anon nologin; end if;
    if not exists (select 1 from pg_roles where rolname = 'authenticated') then create role authenticated nologin; end if;
end $$;
create schema auth;
create table auth.users (id uuid primary key);
create function auth.uid() returns uuid language sql stable
    as $$ select nullif(current_setting('request.jwt.sub', true), '')::uuid $$;
grant usage on schema auth, public to anon, authenticated;
alter default privileges in schema public grant all on tables to anon, authenticated;
SQL
psql -q -v ON_ERROR_STOP=1 "$db" < ../schema.sql 2>&1 | { grep -v NOTICE || true; }
psql -q -v ON_ERROR_STOP=1 "$db" < ../schema.sql 2>&1 | { grep -v NOTICE || true; }   # running it again must work
psql -qtA -v ON_ERROR_STOP=1 "$db" < "$test"
dropdb "$db"
trap - EXIT
done
