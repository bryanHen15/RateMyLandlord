#!/usr/bin/env bash
# Practises a backup and restore between two throwaway local databases and compares every row.
# Needs psql, pg_dump and a local Postgres where the current user is a superuser (PG* variables select it).
set -euo pipefail
cd "$(dirname "$0")"
from="rml_backup_$$" to="rml_restore_$$" out=$(mktemp -d)
cleanup() { dropdb --if-exists "$from"; dropdb --if-exists "$to"; rm -rf "$out"; }
trap cleanup EXIT
for db in "$from" "$to"; do
    createdb "$db"
    sed -n "/<<'SQL'/,/^SQL$/p" run.sh | sed '1d;$d' | psql -q -v ON_ERROR_STOP=1 "$db"
done
url() { echo "dbname=$1"; }
psql -q -v ON_ERROR_STOP=1 "$from" < ../schema.sql 2>&1 | { grep -v NOTICE || true; }
psql -qtA -v ON_ERROR_STOP=1 "$from" >/dev/null <<'SQL'
insert into auth.users select ('00000000-0000-0000-0000-00000000000' || n)::uuid from generate_series(1, 3) n;
insert into moderators values ('00000000-0000-0000-0000-000000000003');
set request.jwt.sub = '00000000-0000-0000-0000-000000000001';
insert into rule_acceptances (version) values (1);
select save_review('1 Test Street, Bronx', 'Acme', '{"id":"10000000-0000-0000-0000-000000000001","maintenance":1,"communication":2,"habitability":3,"lease_fairness":4,"pros":"line one\nline two\t\\.","tags":["Pests"]}');
select save_review('2 Test Street, Bronx', 'Acme', '{"id":"10000000-0000-0000-0000-000000000002","maintenance":5,"communication":5,"habitability":5,"lease_fairness":5}');
delete from reviews where id = '10000000-0000-0000-0000-000000000002';
update reviews set publish_at = now() - interval '1 minute';
set request.jwt.sub = '00000000-0000-0000-0000-000000000002';
insert into review_reports (review_id, reason) values ('10000000-0000-0000-0000-000000000001', 'Spam');
insert into disputes (review_id, role, reason) values ('10000000-0000-0000-0000-000000000001', 'other', 'This never happened.');
set request.jwt.sub = '00000000-0000-0000-0000-000000000003';
select post_reply('10000000-0000-0000-0000-000000000001', 'We fixed it.', 'company email');
select decide_dispute((select id from disputes limit 1), true, 'test');
SQL

file=$(DATABASE_URL=$(url "$from") ../backup/backup.sh "$out")
DATABASE_URL=$(url "$to") ../backup/restore.sh "$file" 2>&1 | { grep -v NOTICE || true; }

everything() {
    psql -qtA -v ON_ERROR_STOP=1 "$1" <<'SQL'
select format('select %L, count(*), md5(coalesce(string_agg(t::text, ''|'' order by t::text), '''')) from %I.%I t',
              schemaname || '.' || tablename, schemaname, tablename)
from pg_tables where schemaname in ('public', 'auth') order by 1 \gexec
SQL
}
diff <(everything "$from") <(everything "$to")
# New rows still get fresh numbers, and a second restore on top is refused.
psql -q -v ON_ERROR_STOP=1 "$to" -c "insert into moderation_log (review_id, action) values (gen_random_uuid(), 'after restore')"
if DATABASE_URL=$(url "$to") ../backup/restore.sh "$file" >/dev/null 2>&1; then
    echo "FAIL: restored over existing reviews" >&2
    exit 1
fi
echo "PASS: backup and restore"
