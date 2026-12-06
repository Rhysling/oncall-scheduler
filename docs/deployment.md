# Deployment (Fly.io)

One Fly machine runs one container: the ASP.NET API serves the SvelteKit build from `wwwroot`. SQLite lives on a
Fly volume at `/data`. Litestream streams every change to a Tigris bucket, and restores from it when the volume is
empty.

| File | Purpose |
| --- | --- |
| `Dockerfile` | Builds the web UI (node), publishes the API (linux-x64), adds Litestream, and creates the runtime image |
| `fly.toml` | App `oncall-scheduler` in `ord`, volume `oncall_data` at `/data`, 1 GB shared CPU, always on |
| `deploy/start.sh` | Entry point: optional one-time seed, Litestream restore, then the app runs under Litestream |
| `deploy/litestream.yml` | The replica: `s3://$BUCKET_NAME/oncall.db` on `fly.storage.tigris.dev` |

Settings that `fly.toml` passes as environment variables:

- `Database__Path=/data/oncall.db`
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

### Re-seeding later

Re-seeding overwrites everything entered in production. First point Litestream at a fresh bucket: run
`fly storage create` with a new name, which replaces the secrets. Then repeat the seed steps.

## Routine deploys

`fly deploy`. Fly's remote builder builds the image, so Docker isn't needed locally.

## Backups and restores

- Litestream replicates continuously while the app runs. Watch it with `fly logs`.
- Fly also snapshots the volume daily (`fly volumes snapshots list <volume-id>`).
- To restore after losing the volume, create a new empty `oncall_data` volume and deploy. `start.sh` restores the
  database from Tigris before the app starts.
- To get a copy locally, run `fly ssh sftp get /data/oncall.db prod.db`. This can catch the database mid-write. For
  a consistent copy, run `litestream restore` locally with the bucket's credentials.
