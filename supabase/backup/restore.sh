#!/usr/bin/env bash
# Puts a backup.sh file into an EMPTY Supabase project (or any database with Supabase's auth schema).
#   DATABASE_URL='postgresql://...' supabase/backup/restore.sh data-....sql
# It refuses a database that already holds reviews. Everything goes in together or not at all.
set -euo pipefail
: "${DATABASE_URL:?Set DATABASE_URL to the database connection string}"
data=${1:?Give the backup file}
here=$(cd "$(dirname "$0")" && pwd)
if [ "$(psql "$DATABASE_URL" -qtAc "select to_regclass('public.reviews') is not null")" = t ] &&
   [ "$(psql "$DATABASE_URL" -qtAc 'select exists (select 1 from public.reviews)')" = t ]; then
    echo "That database already has reviews. Restore only into an empty one." >&2
    exit 1
fi
psql "$DATABASE_URL" -q -v ON_ERROR_STOP=1 --single-transaction -f "$here/../schema.sql"
# "replica" switches triggers off while rows go back exactly as they were; otherwise new publish times
# would be drawn and the daily limits would refuse rows.
psql "$DATABASE_URL" -q -v ON_ERROR_STOP=1 --single-transaction \
    -c 'set session_replication_role = replica' -f "$data" >/dev/null
echo "Restored."
