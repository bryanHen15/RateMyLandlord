#!/usr/bin/env bash
# The app's sync code against real Postgres + PostgREST, in a throwaway database. Needs psql, Docker and the
# .NET SDK. PG* variables must select a server where the current user may create databases and roles.
set -euo pipefail
cd "$(dirname "$0")"
db="rml_e2e_$$"
password="e2e-$RANDOM$RANDOM"
export E2E_DB="$db" E2E_JWT_SECRET="made-up-secret-only-for-this-test-run-$RANDOM$RANDOM"
createdb "$db"
cleanup() {
    docker rm -f "rml-postgrest-$$" >/dev/null 2>&1 || true
    dropdb --force "$db" || true
    psql -q -d postgres -c "drop role if exists rml_authenticator" || true
}
trap cleanup EXIT

psql -q -v ON_ERROR_STOP=1 "$db" <<SQL
-- Just enough of Supabase: its roles, auth.users, auth.uid() and the role PostgREST connects as.
do \$\$ begin
    if not exists (select 1 from pg_roles where rolname = 'anon') then create role anon nologin; end if;
    if not exists (select 1 from pg_roles where rolname = 'authenticated') then create role authenticated nologin; end if;
end \$\$;
drop role if exists rml_authenticator;
create role rml_authenticator login noinherit password '$password';
grant anon, authenticated to rml_authenticator;
create schema auth;
create table auth.users (id uuid primary key);
create function auth.uid() returns uuid language sql stable
    as \$\$ select (nullif(current_setting('request.jwt.claims', true), '')::jsonb ->> 'sub')::uuid \$\$;
grant usage on schema auth, public to anon, authenticated;
alter default privileges in schema public grant all on tables to anon, authenticated;
SQL
psql -q -v ON_ERROR_STOP=1 "$db" < ../schema.sql 2>&1 | { grep -v NOTICE || true; }

docker run -d --name "rml-postgrest-$$" --network host \
    -e PGRST_DB_URI="postgres://rml_authenticator:$password@127.0.0.1:${PGPORT:-5432}/$db" \
    -e PGRST_DB_SCHEMAS=public -e PGRST_DB_ANON_ROLE=anon -e PGRST_JWT_SECRET="$E2E_JWT_SECRET" \
    -e PGRST_SERVER_PORT=3998 postgrest/postgrest:v12.2.12 >/dev/null
for _ in $(seq 60); do curl -sf -o /dev/null http://127.0.0.1:3998/ && break; sleep 1; done

dotnet run --project e2e.csproj
