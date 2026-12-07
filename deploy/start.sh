#!/bin/sh
# Container entry point on Fly.io.
#   1. If /data/seed.db exists (uploaded with `fly ssh sftp`), it replaces oncall.db once. (The Db page's
#      upload and restore now do the same without a restart.)
#   2. With a backup bucket configured (BUCKET_NAME, from `fly storage create`), each database missing from the
#      volume is restored from the backup, and the app runs under Litestream, which streams every change to the
#      bucket.
#   3. Without a bucket, the app runs on its own.
set -e

DB="${Database__Path:-/data/oncall.db}"
ADMIN_DB="${Database__AdminPath:-$(dirname "$DB")/admin.db}"
SEED="$(dirname "$DB")/seed.db"

if [ -f "$SEED" ]; then
  echo "start.sh: replacing $DB with $SEED"
  rm -rf "$DB" "$DB-wal" "$DB-shm" "$(dirname "$DB")/.$(basename "$DB")-litestream"
  mv "$SEED" "$DB"
fi

if [ -n "$BUCKET_NAME" ]; then
  litestream restore -if-db-not-exists -if-replica-exists "$DB"
  litestream restore -if-db-not-exists -if-replica-exists "$ADMIN_DB"
  exec litestream replicate -exec "dotnet /app/OnCall.Api.dll"
fi

echo "start.sh: BUCKET_NAME is not set; running without Litestream backups"
exec dotnet /app/OnCall.Api.dll
