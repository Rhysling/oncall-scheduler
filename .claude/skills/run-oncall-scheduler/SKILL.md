---
name: run-oncall-scheduler
description: Start, run, drive and screenshot the OnCall Scheduler app (ASP.NET API + SvelteKit UI). Use when asked to run or launch the app, check a UI change in a browser, take screenshots of a screen (schedules, providers, facilities, holidays, preferences), generate a schedule through the UI, or smoke-test the running app.
---

Start the API on a throwaway SQLite database and the Vite dev server, then drive the UI in headless
Microsoft Edge with `.claude/skills/run-oncall-scheduler/driver.mjs`: it reads one command per line on
stdin (sign in, seed sample data, navigate, select, fill, click, screenshot, read the API).

All paths are relative to the repo root. This was verified on Windows 11 with Git Bash (the Bash tool);
the stop command uses PowerShell.

## Prerequisites

.NET SDK (the solution targets `net11.0`), Node.js (24 used), and Microsoft Edge (preinstalled on
Windows). The driver uses Edge via Playwright's `channel: 'msedge'`, so no Playwright browser download.

## Setup (once)

```bash
npm install --prefix web                                   # if web/node_modules is missing
npm install --prefix .claude/skills/run-oncall-scheduler   # Playwright for the driver
```

## Run (agent path)

1. Fresh run folder (database, logs, screenshots), outside the repo:

```bash
RUN=$(cygpath -m "$TEMP")/oncall-run && rm -rf "$RUN" && mkdir -p "$RUN"
```

2. API, in the background (Bash tool `run_in_background: true`). `Database__Path` (with admin.db created beside it) keeps your real
   `src/OnCall.Api/data/oncall.db` untouched; Development with no password hash means login admin / admin.

```bash
RUN=$(cygpath -m "$TEMP")/oncall-run && dotnet build src/OnCall.Api -v q -nologo 2>&1 | tail -1 && Database__Path="$RUN/oncall.db" ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5293 dotnet run --no-build --no-launch-profile --project src/OnCall.Api > "$RUN/api.log" 2>&1
```

3. Vite dev server, in the background (it proxies `/api` to port 5293):

```bash
cd web && npx vite dev --port 5173 --strictPort > "$(cygpath -m "$TEMP")/oncall-run/vite.log" 2>&1
```

4. Wait until both answer (401 from `/api/auth/me` through the proxy = both up), then drive:

```bash
timeout 90 bash -c 'until curl -s -o /dev/null -w "%{http_code}" http://localhost:5173/api/auth/me | grep -q 401; do sleep 1; done' && echo ready
RUN=$(cygpath -m "$TEMP")/oncall-run && node .claude/skills/run-oncall-scheduler/driver.mjs "$RUN/shots" <<'EOF'
login
seed
nav /preferences/dates?month=2027-01
wait role=heading:January 2027
value label=Dr Chen, Jan 4, 2027
select "label=Dr Baker, Jan 8, 2027" 3
get /api/preferences/dates?from=2027-01-08&to=2027-01-08
select label=Provider Dr Diaz
fill label=From 2027-01-11
fill label=Through 2027-01-15
click role=button:Apply to 5 days
text form.range p.ok
shot dates
nav /preferences/facilities
texts tfoot td
shot facilities
nav /schedules?month=2027-01
click role=button:Generate a draft
wait role=heading:Score
text .total
shot schedule full
errors
EOF
```

Each command echoes as `> command` followed by its result, or `FAILED: …`; the exit code is 1 if any
command failed. A crash inside the page shows as `PAGE ERROR: …` under the command that caused it.
`confirm()` dialogs (Delete, Publish) are accepted and echoed as `[dialog accepted] …`. Steps time out
after 10 s (`wait`: 60 s). Screenshots land in `$RUN/shots/<name>.png` (on this machine
`C:/Users/<you>/AppData/Local/Temp/oncall-run/shots/`). **Open them and look.**

| command | does |
|---|---|
| `login` | signs in through the login page (env `ONCALL_USER` / `ONCALL_PASSWORD`, default admin / admin) |
| `seed` | sample data via the API: 11 providers (short names DrAdams…DrKhan), North/South/East/West + Old Mill (closed 2026-06-30), Ito active from 2027-01-15, Chen avoids Mondays (weekly rule), MLK Day 2027-01-18, Adams prefers 2027-01-05. Skipped if providers exist |
| `nav <path>` | go to a page and wait for the network to go quiet |
| `wait <target>` | wait until the target exists |
| `click <target>` / `check <target>` | click / tick, then wait for the requests it starts |
| `upload <target> <file path>` | set a file input to a local file (e.g. a CSV on /history), then wait for the requests it starts |
| `select <target> <value>` | choose an option by value or label, then wait for the save |
| `fill <target> <value>` | type into an input (dates as `yyyy-mm-dd`) |
| `value <target>` | the shown text of a select, or an input's value |
| `text <target>` / `texts <css>` | inner text of one element / of all matches, joined with ` \| ` |
| `get <api path>` | GET from the API with the session; prints JSON (check that edits were saved) |
| `shot <name> [full]` | screenshot (`full` = whole page) |
| `errors` | browser console errors so far |
| `sleep <ms>` | pause |
| `viewport <w> <h>` | resize the window (default 1500×1000); smaller makes wide grids overflow |
| `scroll <target> <x> <y>` | scroll a scroll box (e.g. `.grid-wrap`), or `window`, to x, y pixels |
| `box <target>` | an element's top/bottom/width and its scrollable content size, plus the window size |

Targets: `label=<name>`, `role=<role>:<exact name>`, `text=<text>`, or a CSS selector (e.g.
`section:nth-of-type(2) button` = the second rule type's Add button on /rules). `label=` tries an exact
accessible name, then a control inside a `<label>` whose text starts with the words, then "contains".
Grid cells have names like `Dr Chen, Jan 4, 2027` (date grid) and `Dr Adams at North` (facility
grid): full provider name, not the short name.

**Quote `select`/`fill` targets that contain spaces:** `select "label=Kept apart from" Dr Chen`.
Unquoted, the first word is the target and the rest is the value. (`click`, `wait`, `text` and `value`
take the whole rest of the line, so they need no quotes.)

### Against the real dev database

To look at the user's own dev data instead of a throwaway database, start the API in step 2 **without**
`Database__Path` (it then uses `src/OnCall.Api/data/oncall.db`) and **don't run `seed`**. That database
has real user accounts. Sign in there as Claude's own Admin account, not `admin` / `admin`. Its credentials
are in `.env.claude` at the repo root (untracked; keys `ONCALL_DEV_USER`, `ONCALL_DEV_PASSWORD`;
dev only, not in production). Load them into the driver's env without printing them:

```bash
RUN=$(cygpath -m "$TEMP")/oncall-run && set -a && . ./.env.claude && set +a && ONCALL_USER="$ONCALL_DEV_USER" ONCALL_PASSWORD="$ONCALL_DEV_PASSWORD" node .claude/skills/run-oncall-scheduler/driver.mjs "$RUN/shots" <<'EOF'
login
nav /schedules
shot schedules
EOF
```

Edits made here change the user's real dev data. Ask before changing anything there.

5. Stop (PowerShell):

```powershell
foreach ($port in 5293,5173) { Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.OwningProcess -Force -Confirm:$false } }
```

The background tasks then report "failed, exit code 127". That is the kill, not a crash.

## Test

```bash
dotnet test OnCallScheduler.slnx          # 4 test projects
cd web && npm run check && npm test && npm run lint
```

## Gotchas

- **The user's own servers may already be on 5293/5173.** Then your API and Vite exit at once
  ("address in use" / `vite:command-lock`) while the readiness check still passes, and `login` as
  admin / admin times out. Don't stop their servers: drive theirs (real dev database, see above) and
  make no edits, or ask.

- **The `errors` command always shows one or two `401 (Unauthorized)`.** That is the layout's
  `/api/auth/me` check before sign-in. Anything else is real.
- **Edits save in the background.** A cell `<select>` change starts a fetch with no navigation, so
  `networkidle` returns at once. The driver counts in-flight requests and waits for them (`settle`).
  Without that, a `get` right after `select` reads the old data.
- **A `<select>` inside its `<label>` gets the option texts in its accessible name.** So
  `getByLabel('Provider', { exact: true })` finds nothing. A plain "contains" match is not safe
  either: `Preference` matched the rule form's disabled Type select (it has a "Weekly preference"
  option), and the step hung. That is why `label=` tries "label text starts with" before "contains".
- **A page crash leaves every later step timing out.** For example, a Svelte `bind:value` on
  `<input type="number">` holds a number, not a string, and code calling `.trim()` on it threw. The
  page then showed "500 Internal Error". Look for the first `PAGE ERROR:` line, not the timeouts
  after it.
- **Playwright's bundled Chromium may not match the installed Playwright version.** The error was
  `Executable doesn't exist at …chromium_headless_shell-1255…`. Using Edge (`channel: 'msedge'`)
  avoids the download.
- **The seeded data persists in `$RUN/oncall.db`.** Re-running `seed` is a no-op, and edits from
  earlier runs remain (a cell set to Must stays Must). Recreate `$RUN` for a clean slate.
- **Generating a schedule** (`click role=button:Generate a draft`) takes a few seconds and then
  navigates to the new schedule. Wait for `role=heading:Score`, not for the click.

- **Phone layouts are different markup, not just CSS.** At `viewport 428 745` (≤640px wide) date and facility
  preferences show one provider at a time (picker `label=Show provider`, cells still named `Dr Chen, Jan 4, 2027`
  / `Dr Adams at North`), and a schedule shows `.day-cards` instead of the grid. At ≤900px the nav links are behind
  `click role=button:Menu`. A slot's options read `Dr Adams (at WST)` when that provider works elsewhere that day,
  so `select … Dr Adams` fails there: pick someone free.
- **Edge's phone sizing is not an iPhone.** Every iPhone browser (Safari, Chrome, Firefox) is WebKit, and
  some CSS that works in Edge/Chrome fails there (e.g. `position: sticky` on a `<td>` made `display: flex`).
  To check, use Playwright's `webkit` (installed with `npx playwright install webkit` in the skill folder) in
  a small script with `viewport: { width: 428, height: 926 }`. Don't use `devices['iPhone 12 Pro Max']` on
  Windows: with display scaling, `innerWidth` reads 342 while the page lays out at 428, so screenshots are cropped
  at the right edge. Even with the plain viewport, `innerWidth` reads 342; that comes from Windows display scaling,
  not the app.
