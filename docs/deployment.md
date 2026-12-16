# Deployment (Fly.io)

One Fly machine runs one container: the ASP.NET API serves the SvelteKit build from `wwwroot`. Two SQLite databases
live on a Fly volume at `/data`: `oncall.db` (the scheduler's data) and `admin.db` (users, and the snapshots made on
the Db page). Litestream streams every change to both to a Tigris bucket, and restores each from it when it is missing
from the volume.

| File | Purpose |
| --- | --- |
| `Dockerfile` | Builds the web UI (node), publishes the API (linux-x64), adds Litestream, and creates the runtime image |
| `fly.toml` | App `oncall-scheduler` in `ord`, volume `oncall_data` at `/data`, 1 GB shared CPU, always on |
| `deploy/start.sh` | Entry point: optional one-time seed of oncall.db, Litestream restore of each database, then the app runs under Litestream |
| `deploy/litestream.yml` | The replicas: `s3://$BUCKET_NAME/oncall.db` and `s3://$BUCKET_NAME/admin.db` on `fly.storage.tigris.dev` |

Settings that `fly.toml` passes as environment variables:

- `Database__Path=/data/oncall.db` and `Database__AdminPath=/data/admin.db`
- `DataProtection__KeysPath=/data/keys`: the cookie-signing keys, so a redeploy doesn't sign everyone out.
- `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`: Fly's proxy terminates TLS, so the app trusts `X-Forwarded-Proto`.
  This marks the auth cookie Secure.

## First deployment

Litestream is switched on last. A seeded database then becomes the first thing it backs up: Litestream 0.5
numbers its backups by transaction, and swapping in a different database under an existing replica can clash with it.

```sh
fly auth login
fly apps create oncall-scheduler
fly volumes create oncall_data --region ord --size 1 --app oncall-scheduler
fly secrets set Auth__PasswordHash="<hash>" --app oncall-scheduler --stage
fly deploy --ha=false
fly ips allocate-v6 --app oncall-scheduler           # only if the first deploy failed to provision IPs
fly ips allocate-v4 --shared --app oncall-scheduler  # free; a dedicated IPv4 costs extra
```

- **The password hash.** Production refuses to start an empty database without it. It becomes the first admin
  (`admin`) and is unused once seeded users exist. To make one, run
  `dotnet run --project src/OnCall.Api -- hash-password` and type the password.
- **Why `--ha=false`.** It stops Fly starting a second machine. Each machine would get its own volume, and so its
  own database.

### Seed from the local database

Make a single, consistent file (no `-wal`), upload it as `/data/seed.db`, and restart. On start, `start.sh`
swaps it in.

```sh
sqlite3 src/OnCall.Api/data/oncall.db "VACUUM INTO 'seed.db'"
fly machine start --app oncall-scheduler                  # if the machine is stopped
fly ssh sftp put seed.db /data/seed.db --app oncall-scheduler
fly apps restart oncall-scheduler
rm seed.db
```

In Git Bash on Windows, run `export MSYS_NO_PATHCONV=1` first. Otherwise Git Bash rewrites `/data/seed.db` into a
Windows path.

### Turn on backups

```sh
fly storage create --app oncall-scheduler --name oncall-scheduler-backup   # sets BUCKET_NAME and AWS_* secrets
fly secrets deploy --app oncall-scheduler                                  # if the secrets were only staged
```

Check `fly logs` for Litestream starting to replicate (`replicating to … bucket=…`, then `snapshot complete`).

In flyctl 0.4.59, `fly storage create` listed its secrets as Deployed, but the machine never received them. Neither
`fly secrets deploy` nor a redeploy fixed this. Re-setting one secret by hand pushed the whole set:
`fly secrets set BUCKET_NAME=oncall-scheduler-backup`. To check, run `fly ssh console -C env` and look for
`BUCKET_NAME`.

To test a restore without touching the live database:

```sh
fly ssh console -C "litestream restore -o /tmp/restore-test.db /data/oncall.db"
fly ssh sftp get /tmp/restore-test.db restore-test.db
sqlite3 restore-test.db "PRAGMA integrity_check"
```

The seed replaces only oncall.db. Users are in admin.db: a new volume gets the bootstrap admin from the password hash.

### Re-seeding later

Use the Db page instead of `seed.db`: upload the local oncall.db as a snapshot, then restore it. The restore saves
production's data as a snapshot first, writes into the live database without replacing the file (so Litestream carries
on in the same bucket), and leaves users alone. Make the file to upload with
`sqlite3 src/OnCall.Api/data/oncall.db "VACUUM INTO 'upload.db'"`, or download it from the local app's Db page.

## Routine deploys

`.\deploy.ps1` (extra arguments go to `fly deploy`). Fly's remote builder builds the image, so Docker isn't needed
locally. The script stamps the footer with the version: the Fly release the deploy becomes (`fly releases`' latest + 1,
e.g. `v18`) and the git commit, with `*` when there were uncommitted changes. A plain `fly deploy` still works, but the
footer then shows `dev`. Anything else that makes a Fly release (`fly secrets set`, for one) moves Fly's number ahead of
the footer's until the next deploy.

When a deploy brings migrations for oncall.db, startup first saves a snapshot, "Auto before migration to vN". If the
new version misbehaves, restore it from the Db page. An older app version can't open a database migrated past what it
knows, so roll back the code and the data together.

### Deploying the two-database version (migration 0010)

The first deploy with admin.db needs nothing by hand. On start, admin.db is created, oncall.db is snapshotted, the
users in oncall.db are copied to admin.db (same ids, passwords and security stamps, so nobody is signed out), and
migration 0010 drops them from oncall.db. Litestream starts a new replica, `admin.db`, in the same bucket. Check
`fly logs` for `Copied N users from oncall.db to admin.db`, and then for Litestream replicating both databases.

## Backups and restores

- Litestream replicates continuously while the app runs. Watch it with `fly logs`.
- Fly also snapshots the volume daily (`fly volumes snapshots list <volume-id>`).
- Snapshots on the Db page are the everyday undo for the scheduler's data: take one before a risky change, restore it
  if needed. They live in admin.db, so Litestream backs them up too.
- To restore after losing the volume, create a new empty `oncall_data` volume and deploy. `start.sh` restores both
  databases from Tigris before the app starts.
- To get a copy locally, use the Download links on the Db page: each is a consistent copy, made while the app runs.
  (`fly ssh sftp get /data/oncall.db prod.db` can catch the database mid-write.) To use production's data locally,
  stop the local API and put the downloaded oncall.db in `src/OnCall.Api/data/`, deleting any `oncall.db-wal` and
  `oncall.db-shm` there.
