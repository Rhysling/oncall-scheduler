# OnCall Scheduler — Architecture & Decisions

Status: draft, 2026-12-04; no-balancing providers added 2026-12-05; linked facilities ("covered with"), history schedules and printable schedules added 2026-12-06. Sources: [preliminary-plan.md](preliminary-plan.md), [preliminary-plan-answers.md](preliminary-plan-answers.md), the "Provider Scheduling Modification" request (2026-12-05), the "Multi-Coverage Modification" request (2026-12-06), the "Calendar History Modification" request (2026-12-06), and the "Planning Printable Schedules" request (2026-12-06).

## 1. Requirements as understood

- **Unit of coverage:** one calendar day, at one facility, by one provider. Every facility needs exactly one provider on each day it requires coverage. A facility can be marked as not needing coverage on particular dates. A provider covers at most one facility per day, except a facility and the one **covered with** it (below), which count as one, and on weekends a facility and the one it is **covered with on weekends** (below), which also count as one. Nobody ever covers more than two.
- **Identification:** each provider and each facility has an id, a name, and a short identifier for where space is short.
  - A provider has a **short name**: required, 2–12 characters, kept in the case it was typed (only trimmed). Short names are unique among providers, ignoring case.
  - A facility has a **code**: required, 2–5 characters, and always upper case: whatever is typed or sent to the API is trimmed and converted to upper case on entry and edit. Codes are unique among facilities, ignoring case.
  - A provider's short name and a facility's code may be the same. Names are also unique within each kind, ignoring case.
- **Provider active dates:** a provider can join or leave partway through a month. They can only be assigned within their active dates, and their balancing share is reduced in proportion to the time they are active.
- **Backup provider:** optional for each facility and day, entered by hand by the administrator. The solver never assigns it.
- **Scheduling period:** one calendar month per run. Rules that look across months (weekends, balancing) read earlier months as fixed history.
- **Weekend:** Friday, Saturday and Sunday.
- **Holiday:** an observed date, always Monday–Friday. If a holiday falls on a weekend, the administrator enters the observed weekday (e.g. Sun Dec 25 → Mon Dec 26). A holiday observed on a Friday counts as both a holiday and a weekend day.
- **No-balancing providers (NBTPs):** a provider can be marked **No balancing**. An NBTP:
  - is left out of every balancing rule (holidays, weekends, total days, over any window);
  - is never assigned to a facility-day where any rule gives a negative preference: a date of Avoid, Avoid strongly or Forbidden (including weekly rules), or a facility preference of 2, 1 or Cannot;
  - otherwise is assigned only where a rule gives an affirmative preference: a date of Prefer, Prefer strongly or Must (including weekly rules), **or** a facility preference of 4–5. Either one is enough;
  - takes **every** such slot they can, before anyone else is scheduled. Balanced providers then share the remaining slots as before;
  - can be placed **by hand** on any date (except a Forbidden one) at a facility they don't dislike (not 2, 1 or Cannot). The hand edit pins the slot, and the pin makes it a requirement for that NBTP.

  Slots covered by NBTPs, and NBTPs themselves, are not part of any balance calculation. See decision 13 and §5.
- **Linked facilities ("covered with"):** a facility can be **covered with** another, its host (e.g. SEO covered with AH). On each day the linked facility needs coverage:
  - a no-balancing provider may cover it on their own (through their usual rule: affirmative or pinned);
  - otherwise the provider covering the host covers it too, and that counts as **one day** of work for them;
  - a balanced provider never covers it without the host.

  If the host needs no coverage that day, only a no-balancing provider can cover the linked facility; with none available, the month is infeasible and the explanation names the link. One level only: a host is not itself linked, and a host has at most one linked facility. See decision 15 and §8.
- **Weekend-covered facilities ("covered with on weekends"):** a facility W can be **covered with** another facility F **on weekends** (Friday–Sunday), and can name a **weekend fallback** B (in practice SLH with AH, fallback MBMC; SEO is covered with AH every day). On each weekend day W needs coverage:
  - a no-balancing provider may cover it on their own;
  - a balanced provider who **must** work that day and can cover no other facility needing coverage (a linked facility doesn't count) takes W on their own: the Must wins over the pairing (e.g. Takagi on New Year's Day 2027, who can cover only SLH, while Alali covers SEO);
  - otherwise, if F needs coverage and its provider covers it **alone** (not also F's everyday partner: the facility linked to it, SEO, or its host) and may cover W, that provider covers both, as **one day** of work. With AH this means a no-balancing provider covers SEO, so AH has a provider of its own;
  - otherwise (F is closed, F's provider also covers its partner — the usual weekend, one provider at AH and SEO — or F's provider can't cover W), B's provider covers both, if B needs coverage and its provider may cover W. A balanced provider with Cannot at W is kept off B on those days;
  - otherwise (B closed, or B's no-balancing provider isn't allowed at W) W has a provider of its own. A balanced provider with Cannot at W is kept off F (alone) on such days, so this case never arises from them.

  Whether W is paired at all depends only on where the no-balancing providers are (and on such Musts, which are inputs), so it is settled once they are placed (which partner it is paired with can also depend on whether the balanced provider at F has Cannot at W). On weekdays W is an ordinary facility. The rule is required (a hard rule), not a preference. See decision 23 and §13.
- **Part-time providers:** each provider has an FTE percentage, which can change on set effective dates. Balancing targets scale with FTE.
- **Balancing windows:**
  - Total days: a soft target within the month, and balanced (weighted much more heavily) over a rolling 3-month window.
  - Weekend days: balanced over a rolling 3-month window.
  - Holidays: balanced over a rolling 12 months.
  - Backup coverage does not count toward any balancing.
- **Users:** people who sign in, each with a role. An **Admin** may do everything; a **Provider** has no permissions yet (they can sign in and change their own password). Provider self-service may come later, so record who entered each preference. A user has a user name (to sign in), a name, and an optional email and cell phone, each unique, kept for sign-in and recovery later. Users are made inactive rather than deleted, and there is always at least one active Admin.
- **Go-live history:** before the first run, the administrator enters past assignments: at least 12 months, to cover the holiday window. For the same period they also enter the matching holidays and provider FTE periods, because fair shares are computed from them. There is no cold start. `HistoryStartsOn` is set to the start of that imported period. Imported months become **History** schedules (below).
- **Schedule states:** a month's schedule is **Draft** (being worked on; any number per month), **Published** (the month's schedule), or **History** (a record of past coverage). A month has at most one schedule of record: Published or History.
  - **History** is not checked against the rules: rules change, and past months were made under the rules of their day. It still counts as history for balancing later months.
  - A History schedule comes from a history import, or from a Published schedule for the current month or earlier, moved to History by hand. Neither can be undone, and a History schedule is never deleted.
  - A History schedule can be edited freely. Every change is audited, in the same trail it had while published.
- **Workflow:** generate → review score and explanation → edit by hand → re-score → publish → (once the month is under way or over) move to history. Every change after publishing is audited. Published and History schedules feed future balancing.

## 2. Preference scales

The two scales share a hard bottom. Only the date scale has a hard top.

| Date preference (provider × date) | Meaning | Solver treatment |
|---|---|---|
| `Forbidden` | Cannot work this date | Hard: no assignment |
| −2 … +2 | Avoid strongly … prefer strongly (0 = neutral, the default) | Soft: weighted term in the objective |
| `Must` | Must work this date (at any eligible facility) | Hard: exactly one assignment that day |

| Facility preference (provider × facility) | Meaning | Solver treatment |
|---|---|---|
| `Cannot` (0) | Never assign here | Hard: no assignment |
| 1 … 5 | Low … high preference (default 3) | Soft: (3 − pref) × weight per assignment, so 3 costs 0, below 3 costs and above 3 earns a credit; never forces |

If only one facility is eligible for a provider, that provider is effectively "forced" there. This needs no special rule: it follows from the hard constraints. The exact soft ranges and their objective weights can be tuned later. They are stored as integers so the solver gets integer coefficients.

## 3. Solution structure

```
oncall-scheduler/
├─ docs/
├─ web/                      SvelteKit + TypeScript, adapter-static (SPA build)
├─ src/
│  ├─ OnCall.Api/            ASP.NET Core minimal API; serves web/build as static files
│  ├─ OnCall.Domain/         Entities, rule definitions, Evaluator (no external dependencies)
│  ├─ OnCall.Solver/         Builds the CP-SAT model from Domain inputs (only project referencing OR-Tools)
│  └─ OnCall.Data/           Microsoft.Data.Sqlite, raw SQL, numbered .sql migration scripts
├─ tests/                    xUnit, one project per src project
├─ Dockerfile                node build → dotnet publish → one Debian-based runtime image
└─ fly.toml
```

## 4. Key decisions

1. **One process, one container, one Fly machine.** SvelteKit is built as static files and served by the .NET app.
2. **The Evaluator is the single source of truth for scoring.** `OnCall.Domain.Evaluator` scores any complete or partial schedule and returns a cost per rule and per instance (e.g. "Dr. A: back-to-back weekends Mar 6–8 / Mar 13–15, cost 40"). Generated and hand-edited schedules are scored the same way. A test checks that the solver's objective value equals the Evaluator's score for the solver's own output.
3. **Solver: Google OR-Tools CP-SAT** through the `Google.OrTools` NuGet package. Each run has a time limit and reports whether its result is optimal or only feasible. When the hard constraints cannot all be met, report which ones conflict using CP-SAT assumptions (`OnCall.Solver.InfeasibilityExplainer`):
   - A cost-free model puts each rule the administrator entered behind its own switch: coverage needed for a facility-day, a Must date, a Forbidden date, a Cannot facility, a day the provider is inactive, a no-balancing provider's rule that they cover only affirmative or pinned slots.
   - CP-SAT reports a set of rules that can't all hold, and deleting rules one at a time shrinks it to the minimum.
   - That conflict's rules are then set aside and the search repeats, up to 5 conflicts, so the administrator sees every independent problem at once.
   - The structural rules (one provider per facility-day, one facility per provider-day, a host and its linked facility counting as one) are always on and are shown as a standing note. Each linked facility's own rules are behind a switch.
4. **Pinned assignments.** The administrator can pin cells of a draft and re-solve the rest. To the solver, a pin is just another hard constraint.
5. **History is input.** A run for month M loads earlier months as fixed facts. It uses each month's schedule of record (History or Published), or, for a month with none, its latest draft (decision 18). The rolling weekend window, the back-to-back weekend check and holiday balancing use this history, and so do weekends that span two months.
6. **Ad hoc rules are a fixed set of rule types**, each stored with JSON parameters (`OnCall.Domain.AdHocRules`).
   - **Shared fields:** an id, an optional From/To date range, an Enabled flag and a note.
   - **Strength:** Mild, Strong or Hard. A soft rule costs strength × `AdHocRule` weight (10) per occurrence. A Hard rule is a constraint, and it is included in conflict explanations.
   - **Shared checks:** `AdHocChecks.For` expands the rules into concrete checks, which both the Evaluator and the solver read. New types are added in code.

   The approved types (2026-12-04):
   1. `DayOfWeekRule(provider, weekdays, preference)`: a standing date preference on the full date scale (Forbidden … Must). An entry for a specific date takes precedence. It works through `DatePreferenceOf`, so the solver needs no new logic.
   2. `KeepApartRule(providerA, providerB, strength, weekdays?)`: costs one occurrence for each day both are on call.
   3. `RequiresRule(provider, requiredProvider, strength, weekdays?)`: costs one occurrence for each day the provider works without the required provider. It applies in one direction only.
   4. `ConsecutiveDaysRule(provider?, maxDays, strength)`: costs one occurrence for each day beyond the limit, and streaks continue from history. A null provider means everyone, and a provider's own rule replaces the everyone rule for that provider. The app sets up a default "everyone, 3 days, Mild" rule.
   5. `MonthlyLimitRule(provider, minDays?, maxDays?, strength)`: costs one occurrence for each day outside the range in the month.
7. **Schedule lifecycle records:** a `SolverRun` stores a snapshot of its inputs plus its settings, so it can be reproduced. A `Schedule` is Draft, Published or History (decision 16). `AssignmentChange` is an audit table that only gets new rows. What really happened is recorded by editing the History schedule (the separate `actual_coverage` table was retired in migration 0007).
8. **Dates** are stored as ISO `TEXT` and read as `DateOnly`. There are no time zones anywhere.
9. **Deployment:** Fly.io, with a volume for SQLite (`oncall.db` and `admin.db`, decision 19). Litestream backs both up continuously to a Tigris bucket. The app runs behind cookie login. See `docs/deployment.md`.
10. **API contract:** ASP.NET publishes OpenAPI, and the TypeScript client for `web/` is generated from it.
11. **Data layer** (`OnCall.Data`): raw SQL over `Microsoft.Data.Sqlite`.
    - **Migrations:** numbered scripts embedded as `Migrations/NNNN_name.sql`, applied by `Migrator` and recorded in `schema_version`. Each script is applied once, so later changes go in a new script; a released one is never edited. `0002_entity_codes` added the provider and facility codes and gave existing rows a code: the first three letters of the name in upper case, or `P<id>` / `F<id>` where that is too short or shared. `0003_upper_case_codes` upper-cased any existing codes. `0004_provider_no_balancing` added `provider.no_balancing` (0/1, default 0: existing providers stay balanced). `0005_provider_short_name` renamed `provider.code` to `provider.short_name` (existing codes carry over unchanged), allowing 2–12 characters in any case. `0006_facility_covered_with` added linked facilities. `0007_history_schedules` added the History status and rebuilt `schedule` and `assignment_change` (see decision 16); it turns any rows in `actual_coverage` into History schedules, one per month, then drops that table, and stops if such rows fall in a month with a published schedule (constraint `actual_coverage_overlaps_a_published_schedule`), to be resolved by hand. `0009_schedule_history_basis` added `schedule.history_basis` (decision 18); existing drafts get null and must be re-solved before publishing. `0010_users_moved_to_admin_db` drops `app_user` (users are in admin.db now; decision 19). admin.db has its own scripts, `AdminMigrations/NNNN_name.sql` (`MigrationSet.Admin`), and its own `schema_version`; `0001_users_and_snapshots` creates `app_user` (as oncall.db's 0008 had it) and `snapshot`. The migrator runs migrations with foreign keys off, so a table others reference can be rebuilt, and checks the keys (`pragma_foreign_key_check`) before each commits.
    - **Stores:** `ReferenceStore`, `PreferenceStore`, `RuleStore`, `SettingsStore`, `ScheduleStore`, `CoverageStore` and `SolverRunStore` (oncall.db), and `UserStore` and `SnapshotStore` (admin.db), each with its own raw SQL. `ProblemLoader` builds a month's `ScheduleProblem`, and `ProblemSnapshot` saves a run's inputs as JSON.
    - **Rules the database enforces:**
      - at most one schedule of record (Published or History) per month (unique partial index)
      - only a draft can be deleted, and a status only moves forward: Draft → Published → History, or created as History (triggers)
      - `assignment_change` accepts new rows only (triggers); a provider or backup change names a facility and date, a whole-schedule entry (`import`, `history`) has neither (CHECK)
      - provider names and short names, and facility names and codes, are unique ignoring case (`COLLATE NOCASE` unique constraint / index)
      - provider short names are 2–12 characters and facility codes 2–5 upper-case characters, with no surrounding spaces (triggers; SQLite cannot add a CHECK to an existing table, and its `upper()` covers ASCII letters only)
      - holidays must fall Monday–Friday (CHECK)
      - every JSON column must be valid JSON (CHECK)
    - **Duplicates:** `ReferenceStore` checks names, short names and codes before writing and throws `DuplicateValueException` with a readable message (for example "Another provider already uses the short name "Baker" (Baker, Tom).").
    - **History** for solving comes from `CoverageStore.CoverageForSolving`: each month's Published or History schedule (the `coverage_of_record` view), or its latest draft where it has neither (decision 18). Pre-go-live history is imported as History schedules (`ScheduleStore.ImportHistory`).
    - **Facilities** have an optional active date range. Days outside it, and individual closure dates, need no coverage.
    - **Loading a month:** `ProblemLoader` reads 12 months back. It leaves out providers inactive throughout that period, and any rule that names them.
    - **Pins:** a pinned slot is a hard rule when re-solving. A pin that clashes with another hard rule is reported as a conflict that names the pin.
12. **API** (`src/OnCall.Api`): ASP.NET Core minimal APIs under `/api`, described by OpenAPI at `/openapi/v1.json` (Development only) so the SvelteKit client can be generated from it.
    - **Sign-in:** by user name and password, against the `app_user` table in admin.db (`UserStore`). Passwords are PBKDF2-SHA256 hashes, at least 8 characters when set. The session is an HttpOnly, SameSite=Strict cookie carrying the user's id, role and security stamp. Unauthenticated calls get 401, not a redirect.
      - **Authorization:** all of `/api` except `auth` requires the Admin role (403 otherwise). `auth` needs only a signed-in user.
      - **Sessions are checked against the database on every request:** an inactive user, or a session from before a password change (the security stamp changes), is signed out; a changed role or user name applies at once.
      - **First user:** when there are no users, startup creates an Admin from configuration (`Auth:Username`, `Auth:PasswordHash`); create a hash with `dotnet run --project src/OnCall.Api -- hash-password`. After that the setting is ignored. In Development only, with no hash configured, that first login is admin/admin and a warning is logged; elsewhere the app refuses to start without a hash while there are no users.
    - **Errors** are ProblemDetails: 404 for an unknown id, 400 for invalid input (including a provider short name that isn't 2–12 characters or a facility code that isn't 2–5), 409 for a name, short name or code already in use or a database constraint (for example, deleting a published or history schedule). Actions not allowed in a schedule's state (publishing into a month with history, a draft for a history month, moving a future month to history, a pin in history) are 400.
    - **Endpoint groups:**
      - `auth`: login, logout, me (id, user name, name, role), change your own password (needs the current one; your other sessions end)
      - `users`: list, add (with a first password), edit (user name, name, email, cell phone, role, active), set a user's password (ends their sessions)
      - `providers` (with FTE periods; name, `shortName` and notes) and `facilities` (with closures; name, `code` and notes); a provider also has `noBalancing` (optional on input, default false); `holidays`
      - `preferences/dates`, `preferences/facilities`
      - `rules`: the five custom rule types as one flat DTO with a `type` field, checked with the same validation the solver uses
      - `settings`: scoring weights (and their defaults, read-only) and history start date
      - `coverage`: coverage of record, and CSV history import (decision 16)
      - `schedules`: generate, re-solve from a draft (keeps its pins and backups), edit a slot / backup / pin (each edit returns the re-scored schedule with backup warnings), publish, move to history (`POST /schedules/{id}/history`, with an optional reason), copy, rename, delete a draft, audit trail. A History schedule comes back with `evaluation: null` and its `missingDays` instead.
      - `solver-runs`: each run with its inputs saved as JSON
      - `db`: both databases' sizes and oncall.db's schema version; snapshots of oncall.db (list, take, upload a file as one, download, delete, restore); downloads of the live oncall.db and admin.db (decision 19)
    - **Solving:** one solve at a time (a queue of one). The time limit is 1–120 seconds, default 30. Every run is recorded; a draft is saved when a schedule was found.
    - **Databases:** `Database:Path` (default `data/oncall.db` under the app folder) and `Database:AdminPath` (default `admin.db` beside oncall.db). Migrations run at startup (decision 19 gives the order).
    - **The UI** is served from `wwwroot`. Unknown `/api` paths return 404; any other path returns `index.html` for client-side routing.
    - **Proof of optimality:** with many interchangeable providers and few preferences, CP-SAT finds the best schedule quickly but may not prove it is best before the time limit. The status is then Feasible, not Optimal. At real size with real preferences, solves usually finish proven in under 5 seconds.
    - **JSON numbers are strict** (no numbers as strings), so the OpenAPI schema types them as plain numbers. A test checks that every `/api` endpoint appears in the OpenAPI document.
13. **UI** (`web/`): SvelteKit 3 + TypeScript, built with adapter-static as a single-page app (`index.html` fallback, no server rendering).
    - **API client:** `openapi-fetch`, typed by `openapi-typescript` from the API's OpenAPI document. `openapi.json` and the generated `schema.d.ts` are committed, so building the UI doesn't need the API running.
    - **Development:** Vite proxies `/api` to the API, so the browser sees one origin and the SameSite=Strict cookie works as in production.
    - **Session:** the root layout loads `/api/auth/me` and sends signed-out users to `/login?next=…`. Page loads wait for that check. A 401 from any other call (an expired session) also goes to sign-in. A user who isn't an Admin sees no menu and is kept on their account page.
    - **Screens so far:** sign-in; your account (who you are, change your password); users (list, add, edit inline, set a password, North American phone numbers shown as (406) 555-0101); schedules for a month (generate, solver runs); one schedule (day × facility grid with provider, pin and backup per slot; score with plain-language breakdown, hard-rule violations and backup warnings; per-provider days, weekend days and holidays, with no-balancing providers marked "(NB)"; re-solve, copy, rename, publish, move to history, delete; audit trail with a reason for changes to a published or history schedule; a History schedule shows "Not scored" and its missing days, listed and outlined in the grid, instead of the score, and has no pins, re-solve or copy); providers with FTE periods and a No balancing checkbox (shown as a badge in the list); facilities with open dates and days without coverage; holidays; preferences (date preferences as a day × provider month grid that shows weekly-rule values for dates with no entry, plus a date-range form for vacations; facility preferences as a provider × facility matrix with a count of who can work at each facility); custom rules (one section per rule type, each rule as a sentence with an on/off switch, one add/edit form that shows only the fields the type uses); history (CSV import from a file or pasted text: Check runs the API's dry run and lists problems by line, and what the import would do to each month (rows added, facility-days still missing a provider); Import is offered only for the text that passed, and reports the same with a link to each month's History schedule; checks for the history start date, holidays in the window, and history days outside a provider's FTE periods; needed vs. covered facility-days per month from the history start, or 12 months back if that is earlier, through the current month); printable schedules (decision 17), opened in a new window from a "Print view" link on each schedule (list and schedule page) or from the month-range form on the Schedules page; settings (each scoring weight with its unit, a live example in points, its default and an Off marker at 0; save, undo, reset to defaults; the history start date, which can be cleared); Db (decision 19: both databases with sizes and download links; take a snapshot with a note; upload a file as a snapshot; the snapshots newest first with download, restore and delete, each confirmed).
    - **Facility code fields** upper-case letters as they are typed (`CodeInput`). **Provider short name fields** (`ShortNameInput`) keep the case typed.
    - **Facility codes** appear on the Facilities page, in the schedule grid's column headers, in the facility preferences column headers, and in the "(at …)" hint in a slot's provider list. **Provider short names** appear on the Providers page, as the date preferences grid's column headers, and beside each name in the facility preferences matrix.
    - **Grid cost badges** sum a cell's costs; a net credit (a preferred facility) shows in green.
14. **No-balancing providers** (`Provider.NoBalancing`):
    - **Eligibility:** `ScheduleProblem.IsAffirmative` holds when no rule is negative (`IsNegative`) and the date or the facility is affirmative. A pinned slot is also allowed for an NBTP, on any date, if the facility is not disliked (`IsNoBalancingAllowed`). `IsEligible` requires this for an NBTP, so the solver creates no variables elsewhere. `AffirmativeStrength` = date preference above neutral (Prefer 1, Prefer strongly or Must 2) + facility preference above the default (4 → 1, 5 → 2).
    - **Two-stage solve** (`CpSatScheduler`), used only when the month has an NBTP:
      1. Stage 1 builds the hard model for **everyone** (coverage, Must, Forbidden, Cannot, pins, hard custom rules) and maximizes the NBTPs' slots: each is worth a constant larger than all strengths together, plus its strength. So it fills as many affirmative slots as possible, and among equally many, the stronger preferences. Two NBTPs wanting the same slot: the stronger preference wins.
      2. Stage 2 fixes the NBTPs' slots and minimizes the usual objective for the rest.

      Running stage 1 against every hard rule (rather than NBTPs alone) means placing NBTPs can never take a slot a balanced provider needed for a Must date or because of Cannot rules: if a valid schedule exists, one is found. If stage 1 is cut off by the time limit, the result is reported Feasible, not Optimal. Stage 2 gets what is left of the time limit (at least 1 second).
    - **Custom rules for NBTPs:** their consecutive-day limits (their own or the everyone rule) and monthly maximums are Hard, whatever strength they were entered with: going over is a negative preference. A monthly minimum keeps its strength (a separate check). Keep-apart and requires rules between **two** NBTPs are Hard. Between an NBTP and a balanced provider they keep their strength and are scored in stage 2, where the NBTP's days are already fixed. (`AdHocChecks.For` applies these, so the Evaluator, solver and explainer agree.) Note: with the default "everyone, 3 days, Mild" rule, an NBTP is held to 3 days in a row. Give them their own consecutive-days rule to allow more.
    - **Hand edits pin:** `ScheduleStore.SetProvider` pins the slot when the new provider is an NBTP, so the hand edit becomes a requirement. It lasts as long as the pin: Re-solve and Copy keep it; a fresh Generate doesn't; unpinning removes it, and the slot is then a violation again unless it is affirmative. A Forbidden date stays a violation, as for any provider. The schedule screen scores a schedule with its pins (`ScheduleService.Detail`), so a pinned NBTP slot is not flagged.
    - **Scoring:** the stage-2 objective still equals the Evaluator's score. NBTPs are exempt from the weekend rules: a handoff to or from an NBTP costs nothing, and NBTPs have no back-to-back-weekend cost. (Their slots are fixed before these are scored, so the costs would only add a constant.) An NBTP's own date and facility preference costs and credits are still scored, as constants in stage 2. "Takes every affirmative slot" is a stage-1 priority, not a scored rule, so a hand edit that moves an NBTP off an affirmative slot costs nothing. An NBTP on a slot that is neither affirmative nor pinned (for example after unpinning), or pinned at a disliked facility, is a hard-rule violation (`NoBalancingSlot`). A pin at a disliked facility makes the re-solve infeasible, and the explainer names the pin and the NBTP rule (`ConflictKind.NoBalancing`).
    - **The flag is not dated.** Balancing reads the current flag: history by a provider who is an NBTP now is left out, and history from a time they were an NBTP counts if they are balanced now.

15. **Linked facilities** (`Facility.CoveredWithId`, column `facility.covered_with_id`, migration 0006):
    - **Domain:** `ScheduleProblem.HostOf` / `LinkedOf` / `IsLinked`; `IsOneDayOfWork` (one facility, or a host and its linked facility); `CountsAsOwnDay` (a linked assignment alongside the host's doesn't count the day again); `CoveredWithProblem` checks a link (used by `Validate` and `ReferenceStore`).
    - **Solver** (`DayOfWork`, shared with the explainer): at most one unlinked facility per provider-day; a linked facility only alone or with its host; a balanced provider at the linked facility only with the host; on a day both need coverage, the host's provider also covers the linked facility unless another NBTP does. It returns *day literals*, one true exactly when the provider works that day, and every day-based rule uses them: Must, avoided and missed preferred dates, balancing, back-to-back weekends, and custom rules. Facility preference costs and credits stay per assignment, so a double day scores both facilities.
    - **Counting:** balancing leaves linked facilities out altogether (history, totals and counts), so a double day counts once, through the host. Weekend handoffs are not scored at a linked facility: its changes follow the host or the NBTP's placements. An avoided date costs once per day.
    - **Facility preferences:** Cannot at the linked facility keeps a provider off the host on days the host's provider must cover both. An NBTP at the host must also be allowed at the linked facility (affirmative or pinned), unless another NBTP covers it.
    - **Evaluator:** `ProviderDoubleBooked` uses `IsOneDayOfWork`; a balanced provider at the linked facility without the host is `CoveredWith`. The explainer puts each link behind its own switch (`ConflictKind.CoveredWith`).
    - **Loading:** `ProblemLoader` also loads the host of a loaded linked facility, even in a month the host is closed throughout (its days then need no coverage).
    - **Hand edits:** `ScheduleStore.SetProvider` on a host carries the linked slot along when it had the host's old provider (removing the host removes it too); a linked slot held by an NBTP stays. This following does not happen on a History schedule (a Calendar), where each facility is edited on its own (decision 22). The schedule grid offers, in a linked facility's cell, the host's provider ("with NOR") and the NBTPs, and marks a followed cell "via NOR". Per-provider day counts count a double day once.
    - **History import** accepts a provider at a host and its linked facility on the same day, and checks nothing else about links: history records what happened.

16. **History schedules** (`ScheduleStatus.History`, migration 0007):
    - **Schedule of record:** a month has at most one Published or History schedule; `coverage_of_record` reads both. A month in history gets no new drafts (Generate, Re-solve and Copy are refused) and nothing published; drafts made before it are left to be deleted by hand.
    - **Not scored:** `ScheduleService.Detail` returns no evaluation for a History schedule. Instead it lists `MissingDays`: facility-days that needed coverage (facility open, not closed that day; a linked facility on days it needs coverage) with no provider. Only the facility calendar is used, none of the rules.
    - **Edits:** like a published schedule, every provider and backup change is audited with who and an optional reason. Each facility is edited independently — a linked facility does not follow its host (decision 22), since a Calendar records what actually happened. History has no pins: moving to history clears them, setting one is refused, and placing a no-balancing provider doesn't pin.
    - **Moving to history** (`ScheduleStore.MoveToHistory`): only a Published schedule, only for the current month or earlier (the server's local date, `TimeProvider`), never undone. The move is an audit entry (`history`), and the trail it had while published continues.
    - **Import** (`POST /coverage/import`, CSV `date,facility,provider`): each facility by code or name and each provider by short name or name, all ignoring case; import never creates or changes them. A value that is one entity's code or short name and another's name is refused as ambiguous. All or nothing: any error and nothing is imported; `dryRun` checks first. The checks (`HistoryCsv.Parse` and `HistoryCsv.Check`), each reported by line:
      - every provider and facility exists;
      - dates are in the current month or earlier;
      - a facility-day has one provider within the file, and the same provider as any history already recorded for it (a row already recorded is skipped);
      - a month with a Published schedule takes no import (move it to history first).

      One **warning**, which doesn't stop the import: with recorded history and the file together, a provider at more than one facility on a day, other than a host and its linked facility. Unusual, but it happened (2026 has 8 such days), so it is imported as it was. Nothing else is checked: no rules, no preferences. Each month becomes a History schedule ("Imported history"), or adds to the one it has, with one `import` audit entry per schedule ("Imported N rows"). The result lists, per month, the rows added and the facility-days still missing a provider (a warning, not an error). The first import sets the history start date if it isn't set.

17. **Printable schedules** (`/schedules/print`, web only: no new API):
    - **What prints:** `?id=N` prints one schedule of any status; `?from=yyyy-MM&to=yyyy-MM` (at most 36 months) prints the Published or History schedule of each month in the range, and lists the months that have none (no page for them). Drafts are printed only one at a time, by id.
    - **Layout:** one US letter page per month in landscape (CSS `@page`, 0.4 in margins), a Sunday-to-Saturday calendar. Each day lists `Facility.Code-Provider.ShortName` (e.g. `AH-Fouke`), facilities by code, one line per facility, a linked facility on its own line. A facility that needs coverage that day (open, not closed) but has no provider shows `AH-—` in bold. A holiday shows its name next to the date. Backups are not printed. With more than five lines in a day the type gets smaller.
    - **Footer:** the print date and time; the status (DRAFT, PUBLISHED or HISTORY); for a schedule of record, its revision, "Revision N — last changed <date> by <user>", or "Original (no changes)"; and the schedule name and id.
    - **Revisions** come from the audit trail (`printSchedule.revision`): provider and backup edits, not the import or the move to history. One action that changes a host and its linked facility writes two entries; these count once (same person, field, date, old and new provider, at another facility).
    - **Printing:** the page has a Print button and no navigation bar; "Save as PDF" in the browser print dialog makes the PDF. The calendar logic is in `web/src/lib/printSchedule.ts`, with tests.

18. **Month order and out-of-date drafts** (2026-12-07):
    - **Order:** publishing needs every earlier month (from the first month with any schedule) published or history; moving to history needs every earlier month in history. A month with no schedule at all blocks both.
    - **Generating needs every earlier month covered.** Generate and Re-solve are refused while an earlier month (from the first month with any schedule) has no schedule at all, not even a draft (`ScheduleStore.EmptyMonthsBefore`).
    - **A draft stands in for an unpublished month.** A month is solved against each earlier month's schedule of record, or, where there is none, that month's latest draft: the most recently created (highest id; `ScheduleStore.SolvingSourceIdsSql`). The Evaluator scores a draft against the same history. `ScheduleDetailDto.EarlierDrafts` lists, for a draft, the drafts standing in as things are now (`ScheduleStore.DraftsUsedBefore`); the page shows them, linked, in a notice.
    - **Re-solve required when the history changed.** Each generated draft records `history_basis`: a SHA-256 fingerprint (`HistoryBasis.Of`) of the earlier months' assignments the solver loaded and the history start date. Publishing (`ScheduleService.Publish`) recomputes it and refuses a draft whose fingerprint differs, or that has none (made before migration 0009). It differs when a draft that was used is edited, a newer draft replaces it, a different draft is published for that month, or a published or history month is edited or imported into. Publishing the very draft that was used, moving a month to history, and drafts beside a schedule of record don't change it. A copy keeps its source's fingerprint. `ScheduleDetailDto.ResolveReason` says why for a draft that must be re-solved; the page shows it and disables Publish. Other inputs (preferences, rules, weights) aren't part of the fingerprint: the draft's score is always computed against the current ones.

19. **Two databases and snapshots** (2026-12-07):
    - **oncall.db** holds the scheduler's data. **admin.db** holds what a restore must not touch: users (`app_user`, with password hashes and security stamps) and the snapshots of oncall.db. The sign-in cookie isn't in either: it is signed with the Data Protection keys (`/data/keys` on Fly.io).
    - **A snapshot** (`snapshot` table): `id` (AUTOINCREMENT, never reused), `taken` (UTC to the second, `2026-12-07T15:30:00Z`; shown in the browser's time zone), a required `note`, and `filedata`, the whole oncall.db as a BLOB.
    - **Copies of a live database** (snapshots, downloads of oncall.db and admin.db) are made with `VACUUM INTO` a temporary file: one consistent, compact file with no `-wal`, made while the app keeps running. A download's temporary file is deleted once sent.
    - **Upload:** a file is accepted when it is a SQLite database that passes `PRAGMA integrity_check`, has the app's tables (`provider`, `facility`, `schedule`), and is at a schema version no newer than the code's. It is stored as a `VACUUM INTO` copy of itself. It is restored like any other snapshot.
    - **Restore** (`SnapshotStore.Restore`): checks the snapshot as for an upload, saves the live oncall.db as "Auto before restore of Id:nn", then copies the snapshot's pages into the live file with SQLite's backup API. The file is never swapped: open connections stay valid, and Litestream sees an ordinary write and keeps replicating. Before the copy, the live database's Litestream tables (`_litestream_*`) replace the snapshot's own, and the snapshot's page size is matched to the live one. Afterwards migrations run, so an older snapshot is brought up to date (restoring one from before 0010 drops its `app_user` again). Users, and so everyone's session, are untouched.
    - **Keeping requests out during a restore:** `DbGate` lets any number of `/api` requests use oncall.db at once and gives a restore the database alone. The restore waits for running requests (a solve can take up to 120 s; it gives up after 150 s with a 400) and holds new ones until it finishes. `/api/auth` and `/api/db` don't pass through the gate. A reader holding a transaction open (as Litestream does) doesn't block a restore.
    - **Startup order** (`PrepareDatabases` in `Program.cs`): admin.db's migrations; then, if oncall.db has data and migrations to apply, a snapshot "Auto before migration to vN"; then users still in oncall.db's `app_user` are copied to admin.db with their ids, hashes and stamps, only while admin.db has no users (`UserStore.CopyUsersFrom`); then oncall.db's migrations. The bootstrap admin is created only when there are still no users.
    - **Before publishing** (`ScheduleService.Publish`): a snapshot "Before publishing January 2027" (the schedule's month) is saved, then the draft is published. If the publish is refused, that snapshot is deleted again.
    - **Deleting** a snapshot runs `VACUUM` on admin.db so the space is given back.
    - **Access:** the Db page and `/api/db` are for Admins, like the rest. A download of admin.db contains everyone's password hashes.

20. **Phones and tablets** (2026-12-08): the smallest screen designed for is an iPhone 12 Pro Max in portrait, 428 CSS px wide (about 745 px tall in Safari). There are two widths, 640px and 900px, and a touch rule.
    - **Phone layouts** switch in script, not only in CSS, so just one version of a grid is rendered: `phone` in `web/src/lib/viewport.ts` is a Svelte `MediaQuery` for `max-width: 640px`. On a phone:
      - **Date preferences** show one provider at a time. A "Show provider" picker (kept when the month changes), that provider's Forbidden/Avoid/Prefer/Must totals for the month, and a list of days, one full-width select each. A weekly rule is written under the day, since there's no hover. The list scrolls with the page: no inner scroll box to get trapped in, and a drag never lands on a cell. The "Set a range of dates" form starts folded; opening it fills in the provider being shown.
      - **Facility preferences** show one provider at a time too: a row per facility with its select and "n of N can work here".
      - **A schedule** shows a card per day with a row per facility (code, then the same provider select, Pin, cost badge and backup as the grid; the cell is one Svelte snippet, `slotCell`, used by both layouts).
    - **Menu:** at 900px and under (tablets in portrait, phones) the header shows the brand and a Menu button; the links, your account and Sign out open in a panel under it, which closes on navigation or Escape.
    - **Tables** sit in a `.table-scroll` box: a wide table scrolls sideways inside it and the page never does. A row's last cell, when it holds buttons (Edit, Delete…), stays pinned at the right edge; an inline edit form stays within the screen.
    - **Touch:** on phones and touch screens (`pointer: coarse`), fields have 16px text, because iOS zooms the page into a field whose text is smaller, and buttons and fields are at least 2.5rem tall.
    - **No hover:** anything only in a tooltip is also reachable by tap. The schedule's cost badge is a button that lists the cell's costs.
    - **Tablets** get the desktop pages with the menu, finger-sized controls, the schedule's day column pinned while the grid scrolls, and the date grid's selects widened for 16px text. A tablet-specific layout is left for later.
    - **Printable schedules** are unchanged: they are laid out for a letter page.

21. **Departing providers left out of balancing** (2026-12-13): `ScheduleProblem.IsDeparting` flags a provider whose FTE ends during or before the month with no period reaching the next month. `Balancing.Targets` drops them from all four balancing rules (no share, history not counted, no deviation, not eligible to be the largest), so both the Evaluator and the solver inherit it. A surplus they built up before leaving can no longer be worked off, so counting it only inflates the score and distorts the balance among the providers who remain. A provider away this month but with a later period (on leave and returning) is not departing, so balancing resumes when they return; a provider with no FTE periods is always active and never departing. Found from the real January 2027 draft, where Takagi — leaving on the 12th — was ~1096 of the 2630 score on their own, none of it fixable by any choice that month.

22. **History months are shown as a "Calendar"** (2026-12-13, reversing two defaults left open in decision 16): the schedules screens call a History month a "Calendar" — the detail-page notice, the default name of a nameless schedule, the view-only and list-page prose, the print-range helper, and the history page's column. The status badge still reads "History". And a Calendar is edited facility by facility: `ScheduleStore.SetProvider` no longer carries a linked facility along on a History schedule (it still does on drafts and published schedules), because a Calendar records what actually happened and a host and its linked facility could really have been covered by different providers.

23. **Weekend-covered facilities** (`Facility.WeekendWithId` / `WeekendFallbackId`, columns `facility.weekend_with_id` / `weekend_fallback_id`, migration 0011; 2026-12-16):
    - **Domain:** `ScheduleProblem.WeekendWithOf` / `WeekendFallbackOf` / `IsWeekendCovered`; `PartnersOf(f, d)` gives the facilities f may share a provider with on d (a linked facility's host every day; a weekend-covered facility's F and B on weekend days), and `IsOneDayOfWork` and `CountsAsOwnDay` now take the date and use it. `WeekendCoverOn(W, d, noBalancingAt, providerAt?)` returns `WeekendCover.Own`, `With` or `Fallback` (§1). Own-or-paired comes from the no-balancing providers' placements alone, plus `MustWorkOnlyAt(W, d)` (a balanced provider with Must on d who can cover only W; Own, and `AddWeekendCover` adds nothing that day); `providerAt` (the whole schedule, as `WeekendCoverFor` passes it) turns With into Fallback when F's balanced provider may not cover W and B can take it. `LinkProblems` checks the whole set of links so no provider can get three facilities: W is not linked to or by another; F may be linked or a host (its provider takes W only when covering F alone); B is neither linked nor has a facility linked to it; neither F nor B is weekend-covered itself; each facility is named (as F or B) by one weekend-covered facility at most; a fallback needs an F. `Validate` and `ReferenceStore` use it.
    - **Solver** (`DayOfWork.AddWeekendCover`): the case analysis in linear form. With nbW = 1 when an NBTP covers W: for each p at F who can cover W, x[p,F] ≤ x[p,W] + nbW + x[p,P] (P being F's everyday partner, the facility linked to it or its host); a balanced p at F who can't, x[p,F] ≤ nbW + bAvail + x[p,P] (bAvail = 1 when B needs coverage and has no NBTP who can't cover W); F "unavailable" u = 1 when F is closed, otherwise Σ x[p,F] over providers who can't cover W plus Σ (x[p,F] ∧ x[p,P]) over the others; for each p at B who can cover W, x[p,W] + nbW ≥ x[p,B] + u − 1, and for a balanced p who can't, nbW ≥ x[p,B] + u − 1; and a balanced p covers B and W together only when u = 1. The one-facility-a-day rule became pairwise for facilities with partners (a sum would forbid the valid B+W pair alongside L); a pair is skipped when either facility lists the other as a partner, since the relation isn't symmetric (W lists F, F lists only its host). Day literals count a paired day once, as for linked facilities.
    - **Counting:** balancing leaves out W's paired days (`ScheduleProblem.IsBalancedSlot`, `Balancing.CountedDays`); W's own-provider days count like any facility's, so the total to share is still fixed once the NBTPs are placed. History counts W unless the same provider covered F or B that day. Weekend handoffs and split weekends are not scored at W (`WeekendRules.FollowsAnother`).
    - **Evaluator:** `WeekendCoveredWith` when W on a paired day has someone other than the partner's provider, or when a balanced provider pairs W with a partner on a day W needs its own. The explainer puts each W behind its own switch (`ConflictKind.WeekendCoveredWith`).
    - **Loading:** `ProblemLoader` also loads F and B, even in a month they are closed throughout.
    - **Hand edits** (`ScheduleStore.SetProvider`, not on a History schedule, weekend days only): after an edit to F, F's everyday partner or B, W is re-paired: F's provider if they now cover F alone (and don't have Cannot at W while B has a provider), otherwise B's provider (whoever had W loses it). With neither, W keeps its provider, or is cleared if it had the edited facility's old provider. An NBTP covering W on their own (at neither F nor B) is left in place. Other eligibility isn't checked here; the score reports a pairing that breaks it.
    - **UI:** Facilities has "Covered with on weekends" and "Weekend fallback" (and a Weekends column). The schedule grid and List view mark a paired W cell "via NOR" (`web/src/lib/partners.ts`), and per-provider day counts count it once. The print view is unchanged.
    - **History import** is unchanged (no further imports are planned).

## 5. Solver model sketch

Variables: `x[p,f,d] ∈ {0,1}`, true when provider p covers facility f on day d.

Hard constraints:
- ∀ f, d where f requires coverage on d: Σₚ x[p,f,d] = 1 (each facility covered by exactly one provider); no variables exist for days that don't require coverage
- p is outside their active dates on d → no variables for p on d
- ∀ p, d: Σ_f x[p,f,d] ≤ 1 (one facility per provider per day), except that a linked facility L may be covered together with its host H; a balanced p has x[p,L,d] ≤ x[p,H,d]; and x[p,H,d] ≤ x[p,L,d] + Σ_{NBTP q≠p} x[q,L,d] on days both need coverage (decision 15); on weekend days a weekend-covered facility W may also be covered together with F or B, as decision 23 sets out
- date `Forbidden` → Σ_f x[p,f,d] = 0; date `Must` → Σ_f x[p,f,d] = 1
- facility `Cannot` → x[p,f,·] = 0
- pinned cells → x fixed
- no-balancing provider → no variables on slots that are neither affirmative nor pinned (at a facility they don't dislike); their slots are fixed by stage 1 before the objective below is optimized (decision 14)

Soft terms (weighted and summed into one objective to minimize):
- date preference and facility preference
- weekend handoff: penalty each time the provider at a facility changes from Fri → Sat or Sat → Sun (skipped where the facility is closed, or where either provider is a no-balancing provider)
- back-to-back weekends: penalty when p works any day of weekend w and of weekend w+1 (w−1 comes from history); not applied to no-balancing providers
- weekends spanning two months: only known days count (this month, plus history on or after its start). In April's run, Fri Apr 30 is scored alone. May's run treats Apr 30 as history and favors the same provider at that facility on May 1–2. Implemented in `OnCall.Domain.Scoring.WeekendRules`; default weights are 20 per handoff and 40 per back-to-back pair.
- total-day balancing: deviation from the FTE-scaled share within the month (light weight) and over the rolling 3-month window (heavy weight)
- weekend balancing: deviation of each provider's weekend days from their FTE-scaled share over the rolling 3-month window
- holiday balancing: deviation from the FTE-scaled share over the rolling 12 months
- ad hoc rule terms

Balancing (implemented in `OnCall.Domain.Scoring.Balancing`, shared by the Evaluator and the solver):
- **Fair share is a constant.** Every facility-day needing coverage gets exactly one provider, so the total to share out in a window is fixed in advance: assignments in history within the window, plus the current month's facility-days needing coverage (on matching days only: all days, weekend days, or holidays).
- **Linked facilities are left out** (decision 15): their facility-days and assignments, in history too, so a day covering a host and its linked facility counts once.
- **Weekend-covered facilities' paired days are left out** (decision 23); their own-provider days count.
- **No-balancing providers are left out:** they have no share, their history doesn't count, and the slots they cover this month are subtracted from the total. That subtraction depends on the schedule, so `Balancing.Targets` takes the month's assignments. In the solver the total is a constant again, because stage 1 has already fixed the NBTPs' slots.
- **Departing providers are left out too** (decision 21): `Balancing.Targets` drops anyone `ScheduleProblem.IsDeparting` flags, so their history isn't counted, they get no share and no deviation (nor can they be the largest). Their current-month days are *not* subtracted from the total (unlike NBTPs' are), so the share is the remaining providers' fair share of the whole month; since a departing provider carries no deviation either way, the solver has no reason to prefer or avoid giving them days, and the Evaluator and solver still agree.
- **Share formula** (over balanced providers only): `share_p = total × w_p / Σw`, where `w_p` = Σ over matching days in the window of the provider's FTE % that day. This covers part-time providers, FTE changes, and providers who join or leave partway through. Shares are rounded to tenths of a day and stored as integers.
- **Cost per rule** = weight × (Σ_p |10·count_p − share_p| + max_p of the same), in tenths of a day. The solver models each |…| and the max exactly, so its objective equals the Evaluator's score even for non-optimal solutions.
- **The max is over providers active this month** (`Balancing.CountsForLargest`: an active day in the month). A provider away this month but returning later (so not departing, decision 21) is still balanced, yet has a fixed deviation from history that nothing this month can change; it stays in the sum but is kept out of the max, which would otherwise take the extra push away from the providers working now (decided 2026-12-06; for providers gone for good this is superseded by decision 21, which drops them from balancing entirely).
- **Windows** end with the month being scheduled, and never start before history does (`HistoryStartsOn`, otherwise inferred from the earliest history assignment). This means months before record-keeping began don't count as months in which nobody worked.
- **Default weights (per tenth of a day):** month total 1, rolling 3-month total 4, rolling 3-month weekend days 3, rolling 12-month holidays 3. Date preferences cost 10 per level, facility preferences 3 per level away from the default (3), a credit above it. Every slot that needs coverage gets exactly one provider, so scoring from the default rather than from 5 only shifts the total by a constant and picks the same schedule; it makes a month with no facility preferences score 0 for that rule.

## 6. Resolved questions (2026-12-04)

1. **Holidays observed on Friday.** Friday is a weekend day here. If a holiday is observed on a Friday (e.g. Sat Jul 4 → Fri Jul 3), does it count as a holiday, a weekend day, or both?
- Holidays observed on a Friday would count as both a weekend day and a holiday.

2. **Balancing total days.** The plan balances holidays and weekends. Should each provider's total number of days in the month also be balanced, FTE-scaled? (Assumed **yes**.)
- Total days within the month should be soft balanced, not a strict requirement.
- Total days should be fully balanced over the same rolling 3 month window as the weekends rule.

3. **Holiday horizon.** Over what period are holidays balanced: calendar year, rolling 12 months, or something else?
- Rolling 12 months.

4. **Facility and provider active dates.** Can a facility be open only some days, or a provider join or leave mid-month? (Assumed **yes**: both get active date ranges, and FTE gets effective dates.)
- A facility may not require coverage on certain dates.
- A provider may join or leave mid-month.

5. **Backups in balancing.** Does backup coverage count toward any balancing? (Assumed **no**. Backups are only checked for conflicts, such as a backup who is the same day's primary elsewhere or is `Forbidden` that date.)
- Correct.

## 7. No-balancing providers: questions resolved (2026-12-05)

The modification request asked whether the change creates unaddressed logic conflicts or implementation issues. These came up, and were decided as follows:

1. **What counts as an affirmative preference?** Date preferences and facility preferences can both be affirmative.
- Either is enough: an affirmative date at a facility that isn't disliked, or a facility of 4–5 on a date that isn't disliked.

2. **Must an NBTP take every affirmative slot, or may they only go there?**
- Every one they can (one facility per day), stronger preferences first. Balanced providers get what is left.

3. **Conflict: a separate first step can take a slot that a balanced provider needs** (their Must date, or the only facility they may cover), leaving step 2 with no solution.
- Step 1 is a priority stage of one solve: it maximizes NBTP slots while every hard rule for everyone still holds, then step 2 fixes those slots. No false "infeasible".

4. **Custom rules that depend on other assignments** (keep apart, requires, consecutive days, monthly limits).
- An NBTP's own consecutive-day and monthly maximums are hard; keep-apart and requires between two NBTPs are hard; between an NBTP and a balanced provider they are scored normally in step 2.

5. **Hand edits** (decided after review, 2026-12-05). Can the administrator place an NBTP outside their affirmative slots?
- Yes, on any date at a facility that isn't negative or Cannot. The hand edit pins the slot, and the pin changes the NBTP's rule to require that facility/date. It lasts as long as the pin, in that schedule and its re-solves and copies. A Forbidden date is still a violation, as for any provider.

6. **Weekend costs** (decided after review, 2026-12-05). Since an NBTP's weekend days are fixed before the rest is scored, their handoff and back-to-back costs could not change anything.
- NBTPs are exempt: no cost for a handoff to or from an NBTP, and no back-to-back-weekend cost for an NBTP.

Also settled in implementation, without a separate question (decision 14): the flag is not dated; an NBTP's own date and facility preference costs and credits are still scored (as constants).

## 8. Linked facilities: questions resolved (2026-12-06)

The "Multi-Coverage Modification" request: on days when a facility (ABC; in practice SEO) is not covered by a no-balancing provider, the provider covering another facility (DEF; in practice AH) also covers it. The 2026 history matches: SEO was covered by the AH provider on 180 days and by a no-balancing provider alone on 184. Questions raised, and the answers given:

1. **Configured or hard-coded?** A facility setting, "covered with", one level only.
2. **Who may cover the linked facility alone?** Any no-balancing provider; a balanced provider only together with the host.
3. **May an NBTP cover the host?** Yes, and then the linked facility too, if both are allowed for them (or another NBTP covers the linked one).
4. **Balancing weight of a double day:** one day.
5. **Facility preferences:** Cannot at the linked facility is a hard rule; both facilities' preferences are scored.
6. **Host closed, linked facility open, no NBTP available:** infeasible, and the explanation names the link.
7. **Weekend handoffs at the linked facility:** not scored; only the host's are.
8. **Hand edits:** the linked cell follows the host; it can be set to an NBTP, or back to the host's provider.
9. **History import:** accepts the pair as it happened; nothing else is checked.
10. **Display:** the linked cell shows the host's provider marked "via" the host's code.

## 9. History schedules: questions resolved (2026-12-06)

The "Calendar History Modification" request: a third schedule state, History, for past months that should not be evaluated against today's rules; imports create it; a published schedule for the current month or older can be moved to it; it can be edited without validation, with an audit trail that continues the published one. Questions raised, and the answers given:

1. **Imported coverage and History both record what happened.** `actual_coverage` is retired; imports become History schedules, and Published plus History schedules are the coverage of record.
2. **One schedule of record per month** (Published or History). No publishing and no new drafts for a month in history; drafts already there are left to be deleted by hand.
3. **Import into a month that has a History schedule:** adds to it. A row already there is skipped; a different provider for a recorded facility-day fails the import.
4. **Import into a month that has a Published schedule:** fails.
5. **One provider at two facilities on a day** (not a host and its linked facility): first kept as an error; changed to a **warning** after the 2026 file turned out to have 8 such days that really happened. They are imported as they were. Balancing counts history by facility-day, so such a day counts as two.
6. **Missing dates:** a facility-day that needed coverage and has no provider. Flagged in the import result (not an error) and on the History schedule itself.
7. **Deleting or reverting a History schedule:** never.
8. **Edits to History:** each facility is edited independently — a linked facility does not follow its host (decision 22; it "still follows" was the default until 2026-12-13); backups kept; no pins; the import is one audit entry per schedule.
9. **Moving to history:** by hand only.
10. **History still counts for balancing;** only scoring against the current rules is dropped.
11. **Naming:** History months are shown as a "Calendar" (decision 22; the screens kept "schedule" until 2026-12-13, then switched at the user's request).

## 10. Printable schedules: questions resolved (2026-12-06)

The "Planning Printable Schedules" request: a simple calendar of a schedule to view on screen or print to PDF, on one landscape letter page per month, each assignment as `Facility.Code-Provider.ShortName`, with the print date, the status and a version marker at the bottom; for one schedule or a range of months of Published and History schedules; links where schedules are managed, opening a new window. Questions raised, and the answers given:

1. **Notes such as "(SF rd)" in the example:** left out; the app has no data for them.
2. **Version marker:** schedules have no numbered versions, so the footer shows a revision count and the last change (date and who), counted from the audit trail.
3. **Linked facilities:** each on its own line, as in the example.
4. **Access:** the same as the Schedules page (administrators).
5. **Format:** an HTML print page; the browser makes the PDF. No PDF library on the server.
6. **Range:** a From and To month; months without a schedule of record are skipped and listed.
7. **Order within a day:** by facility code.
8. **Gaps and holidays:** an uncovered facility-day shows `Code-—`; a holiday shows its name.

## 11. Database snapshots: questions resolved (2026-12-07)

The "Planning: Database Snapshots and Restructuring" request: snapshots of oncall.db (take with a required note, list newest first, download, restore and delete with confirmation, an automatic snapshot before each restore), downloads of the live databases, and users moved to their own database so a restore never brings back old users or sign-ins. Questions raised, and the answers given:

1. **Copying a live database:** `VACUUM INTO` a temporary file, as proposed.
2. **Locks during a restore:** the file isn't replaced; the backup API writes the snapshot into it, behind `DbGate` (decision 19).
3. **Moving production data:** automatic at startup, with users keeping their ids, passwords and sessions.
4. **Name of the new database:** `admin.db`.
5. **Upload:** added. A file uploaded on the Db page becomes a snapshot, which replaces the `seed.db` procedure for later re-seeding.
6. **A snapshot before migrations:** added, taken at startup when oncall.db has migrations to apply.

## 12. Mobile UI: questions resolved (2026-12-08)

The "Planning: Mobile UI" request: the app usable in phone browsers, down to an iPhone 12 Pro Max in portrait (landscape acceptable if needed), still professional, with as little sideways scrolling as possible; the date preferences grid in particular (titles always visible, no editing a cell by mistake while dragging, no getting trapped in the grid's scroll box). Questions raised, and the answers given:

1. **What matters most on a phone:** viewing a schedule, entering date preferences and vacations, then editing a schedule slot. Rules, Settings, Db and Users are usable but not tailored.
2. **Date preferences on a phone:** one provider at a time as a list of days (chosen over a month calendar with a pop-up picker).
3. **Tablets:** covered by the menu and touch sizing now; a tablet layout later (decision 20).
4. **Branch:** `feature/mobile-ui`, tested locally before merging to main.

## 13. Weekend multi-coverage: questions resolved (2026-12-16)

The "Weekend Multi-Coverage Modification" request: on weekends, when the provider covering F1 (AH) is not covering F2 (SEO, covered with AH), they also cover F3; as a fallback, F3 has an alternate primary facility whose provider covers it; nobody covers more than two facilities. The 2026 history had this only 6 times (AH with SLH while a no-balancing provider covered SEO), so it is a new policy. Questions raised, and the answers given:

1. **Which facilities?** F3 is MBMC; its fallback is SLH. If MBMC is closed, SLH has a provider of its own as before.
2. **Required or preferred?** Required (a hard rule).
3. **When does the fallback apply?** Only when the pairing with AH can't happen: AH is closed, or AH has a no-balancing provider who isn't allowed at MBMC (and no other no-balancing provider covers MBMC). A balanced provider with Cannot at MBMC is kept off AH on paired days instead; Cannot doesn't trigger the fallback. This keeps every day's case settled once the no-balancing providers are placed. When AH's provider covers SEO, MBMC has a provider of its own (no fallback).
4. **No pairing possible** (e.g. AH unavailable and SLH closed): MBMC has a provider of its own.
5. **Other cases:** SEO closed and AH open → AH's provider takes MBMC; a no-balancing provider may cover MBMC alone, which releases the pairing; a no-balancing provider at AH or SLH takes MBMC only if allowed there (at AH, otherwise the fallback applies; at SLH, otherwise MBMC has its own).
6. **Configuration:** general facility settings ("covered with on weekends", "weekend fallback"), with checks that keep any provider to two facilities a day.
7. **Balancing:** a paired MBMC day counts once, through AH or SLH; a day MBMC has its own provider counts as a day. The historical undercount this might cause is ignored.
8. **Weekend handoffs at MBMC:** not scored (nor split weekends).
9. **Existing data:** the January and February 2027 drafts will be regenerated by the user. No more history imports, so the import is unchanged.
10. **Hand edits:** MBMC follows AH or SLH; SEO set to a no-balancing provider moves MBMC to AH's provider; SEO set back to AH's provider leaves the three-facility day for the user to fix (the score reports it).

**Revised the same day (2026-12-16), after the first cut paired MBMC with AH:** the user's rule is "if SEO is not covered by AH's provider, SEO's provider covers SLH, else MBMC's provider covers SLH." So W = SLH, F = SEO (linked to AH), B = MBMC, and the fallback now also applies when F's provider covers F's everyday partner (previously W then had its own provider). If MBMC is closed or its no-balancing provider isn't allowed at SLH, SLH has its own provider; a balanced provider with Cannot at SLH is kept off MBMC on paired weekend days. Answers 1, 3, 5 and 10 above are superseded by this; a linked facility may now be the weekend-with facility. Hand edits re-pair SLH instead of leaving a three-facility day.

**Revised again the same day:** the user's rule, restated: "If SEO is covered by a no-balancing provider then AH gets its own provider. On a weekend that AH provider should also cover SLH unless he cannot. If the AH provider also covers SEO (or cannot cover SLH), the MBMC provider should cover SLH. If that is infeasible, SLH gets its own provider." So F = AH, not SEO: W = SLH, F = AH, B = MBMC; SEO's no-balancing provider covers SEO only. A balanced provider at AH with Cannot at SLH passes SLH to MBMC (chosen over keeping them off AH), and is kept off AH only when MBMC can't take SLH; this keeps Own-or-paired, and so the fairness totals, settled by the no-balancing providers alone.
