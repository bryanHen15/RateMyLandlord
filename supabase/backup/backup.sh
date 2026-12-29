#!/usr/bin/env bash
# Saves the shared database's rows to a dated file, readable only by you. The free Supabase plan keeps no backups.
#   DATABASE_URL='postgresql://...' supabase/backup/backup.sh [folder]
# Get the connection string from Supabase (Connect, "Session pooler") and never put it, or the file, in the
# repository: the file holds every review with its anonymous author ID and the sign-in sessions.
set -euo pipefail
: "${DATABASE_URL:?Set DATABASE_URL to the database connection string}"
dir=${1:-$HOME/building-rater-backups}
umask 077
mkdir -p "$dir"
if git -C "$dir" rev-parse --is-inside-work-tree >/dev/null 2>&1; then
    echo "Refusing to write a backup inside a git repository: $dir" >&2
    exit 1
fi
file="$dir/data-$(date -u +%Y%m%dT%H%M%SZ).sql"
pg_dump --dbname="$DATABASE_URL" --data-only --no-owner --no-privileges \
    --table='public.*' --table=auth.users --table=auth.identities --table=auth.sessions --table=auth.refresh_tokens \
    --file="$file"
echo "$file"
