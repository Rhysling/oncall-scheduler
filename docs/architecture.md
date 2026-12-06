# OnCall Scheduler — Architecture & Decisions

Status: draft, 2026-12-04; no-balancing providers added 2026-12-05; linked facilities ("covered with") added 2026-12-06. Sources: [preliminary-plan.md](preliminary-plan.md), [preliminary-plan-answers.md](preliminary-plan-answers.md), the "Provider Scheduling Modification" request (2026-12-05), and the "Multi-Coverage Modification" request (2026-12-06).

## 1. Requirements as understood

- **Unit of coverage:** one calendar day, at one facility, by one provider. Every facility needs exactly one provider on each day it requires coverage. A facility can be marked as not needing coverage on particular dates. A provider covers at most one facility per day, except a facility and the one **covered with** it (below), which count as one.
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
- **Part-time providers:** each provider has an FTE percentage, which can change on set effective dates. Balancing targets scale with FTE.
- **Balancing windows:**
  - Total days: a soft target within the month, and balanced (weighted much more heavily) over a rolling 3-month window.
  - Weekend days: balanced over a rolling 3-month window.
  - Holidays: balanced over a rolling 12 months.
  - Backup coverage does not count toward any balancing.
- **Users:** only the administrator for now. Provider self-service may come later, so record who entered each preference.
- **Go-live history:** before the first run, the administrator enters past assignments: at least 12 months, to cover the holiday window. For the same period they also enter the matching holidays and provider FTE periods, because fair shares are computed from them. There is no cold start. `HistoryStartsOn` is set to the start of that imported period.
- **Workflow:** generate → review score and explanation → edit by hand → re-score → publish. Every change after publishing is audited. Recorded actual coverage feeds future balancing.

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
5. **History is input.** A run for month M loads earlier months as fixed facts. It uses actual coverage where recorded and the published schedule otherwise. The rolling weekend window, the back-to-back weekend check and holiday balancing use this history, and so do weekends that span two months.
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
7. **Schedule lifecycle records:** a `SolverRun` stores a snapshot of its inputs plus its settings, so it can be reproduced. A `Schedule` is Draft or Published. `AssignmentChange` is an audit table that only gets new rows. `ActualCoverage` is kept separate from the published schedule.
8. **Dates** are stored as ISO `TEXT` and read as `DateOnly`. There are no time zones anywhere.
9. **Deployment:** Fly.io, with a volume for SQLite. Backups go through Litestream (or a scheduled snapshot) to Tigris or S3. The app runs behind cookie login for a single admin account.
10. **API contract:** ASP.NET publishes OpenAPI, and the TypeScript client for `web/` is generated from it.
11. **Data layer** (`OnCall.Data`): raw SQL over `Microsoft.Data.Sqlite`.
    - **Migrations:** numbered scripts embedded as `Migrations/NNNN_name.sql`, applied by `Migrator` and recorded in `schema_version`. Each script is applied once, so later changes go in a new script; a released one is never edited. `0002_entity_codes` added the provider and facility codes and gave existing rows a code: the first three letters of the name in upper case, or `P<id>` / `F<id>` where that is too short or shared. `0003_upper_case_codes` upper-cased any existing codes. `0004_provider_no_balancing` added `provider.no_balancing` (0/1, default 0: existing providers stay balanced). `0005_provider_short_name` renamed `provider.code` to `provider.short_name` (existing codes carry over unchanged), allowing 2–12 characters in any case.
    - **Stores:** `ReferenceStore`, `PreferenceStore`, `RuleStore`, `SettingsStore`, `ScheduleStore`, `CoverageStore` and `SolverRunStore`, each with its own raw SQL. `ProblemLoader` builds a month's `ScheduleProblem`, and `ProblemSnapshot` saves a run's inputs as JSON.
    - **Rules the database enforces:**
      - at most one published schedule per month (unique partial index)
      - a published schedule cannot be deleted or un-published (triggers)
      - `assignment_change` accepts new rows only (triggers)
      - provider names and short names, and facility names and codes, are unique ignoring case (`COLLATE NOCASE` unique constraint / index)
      - provider short names are 2–12 characters and facility codes 2–5 upper-case characters, with no surrounding spaces (triggers; SQLite cannot add a CHECK to an existing table, and its `upper()` covers ASCII letters only)
      - holidays must fall Monday–Friday (CHECK)
      - every JSON column must be valid JSON (CHECK)
    - **Duplicates:** `ReferenceStore` checks names, short names and codes before writing and throws `DuplicateValueException` with a readable message (for example "Another provider already uses the short name "Baker" (Baker, Tom).").
    - **History** comes from the `coverage_of_record` view: actual coverage where recorded, otherwise the published schedule. Pre-go-live history is imported into `actual_coverage` with source `import`.
    - **Facilities** have an optional active date range. Days outside it, and individual closure dates, need no coverage.
    - **Loading a month:** `ProblemLoader` reads 12 months back. It leaves out providers inactive throughout that period, and any rule that names them.
    - **Pins:** a pinned slot is a hard rule when re-solving. A pin that clashes with another hard rule is reported as a conflict that names the pin.
12. **API** (`src/OnCall.Api`): ASP.NET Core minimal APIs under `/api`, described by OpenAPI at `/openapi/v1.json` (Development only) so the SvelteKit client can be generated from it.
    - **Sign-in:** a single admin account. The password is stored as a PBKDF2-SHA256 hash in configuration (`Auth:PasswordHash`); create one with `dotnet run --project src/OnCall.Api -- hash-password`. The session is an HttpOnly, SameSite=Strict cookie. Unauthenticated calls get 401, not a redirect. In Development only, with no hash configured, the login is admin/admin and a warning is logged; elsewhere the app refuses to start without a hash.
    - **Errors** are ProblemDetails: 404 for an unknown id, 400 for invalid input (including a provider short name that isn't 2–12 characters or a facility code that isn't 2–5), 409 for a name, short name or code already in use or a database constraint (for example, deleting a published schedule).
    - **Endpoint groups:**
      - `auth`: login, logout, me
      - `providers` (with FTE periods; name, `shortName` and notes) and `facilities` (with closures; name, `code` and notes); a provider also has `noBalancing` (optional on input, default false); `holidays`
      - `preferences/dates`, `preferences/facilities`
      - `rules`: the five custom rule types as one flat DTO with a `type` field, checked with the same validation the solver uses
      - `settings`: scoring weights (and their defaults, read-only) and history start date
      - `coverage`: coverage of record, actual coverage, and CSV history import (`date,facility,provider`; each facility by code or name and each provider by short name or name, all ignoring case (import never creates or changes them); a provider may cover one facility a day, or a host and its linked facility, and a value that is one entity's code or short name and another's name is refused as ambiguous; `dryRun` to check first; all-or-nothing; sets the history start date if it isn't set)
      - `schedules`: generate, re-solve from a draft (keeps its pins and backups), edit a slot / backup / pin (each edit returns the re-scored schedule with backup warnings), publish, copy, rename, delete a draft, audit trail
      - `solver-runs`: each run with its inputs saved as JSON
    - **Solving:** one solve at a time (a queue of one). The time limit is 1–120 seconds, default 30. Every run is recorded; a draft is saved when a schedule was found.
    - **Database:** `Database:Path` (default `data/oncall.db` under the app folder). Migrations run at startup.
    - **The UI** is served from `wwwroot`. Unknown `/api` paths return 404; any other path returns `index.html` for client-side routing.
    - **Proof of optimality:** with many interchangeable providers and few preferences, CP-SAT finds the best schedule quickly but may not prove it is best before the time limit. The status is then Feasible, not Optimal. At real size with real preferences, solves usually finish proven in under 5 seconds.
    - **JSON numbers are strict** (no numbers as strings), so the OpenAPI schema types them as plain numbers. A test checks that every `/api` endpoint appears in the OpenAPI document.
13. **UI** (`web/`): SvelteKit 3 + TypeScript, built with adapter-static as a single-page app (`index.html` fallback, no server rendering).
    - **API client:** `openapi-fetch`, typed by `openapi-typescript` from the API's OpenAPI document. `openapi.json` and the generated `schema.d.ts` are committed, so building the UI doesn't need the API running.
    - **Development:** Vite proxies `/api` to the API, so the browser sees one origin and the SameSite=Strict cookie works as in production.
    - **Session:** the root layout loads `/api/auth/me` and sends signed-out users to `/login?next=…`. Page loads wait for that check. A 401 from any other call (an expired session) also goes to sign-in.
    - **Screens so far:** sign-in; schedules for a month (generate, solver runs); one schedule (day × facility grid with provider, pin and backup per slot; score with plain-language breakdown, hard-rule violations and backup warnings; per-provider days, weekend days and holidays, with no-balancing providers marked "(NB)"; re-solve, copy, rename, publish, delete; audit trail with a reason for changes to a published schedule); providers with FTE periods and a No balancing checkbox (shown as a badge in the list); facilities with open dates and days without coverage; holidays; preferences (date preferences as a day × provider month grid that shows weekly-rule values for dates with no entry, plus a date-range form for vacations; facility preferences as a provider × facility matrix with a count of who can work at each facility); custom rules (one section per rule type, each rule as a sentence with an on/off switch, one add/edit form that shows only the fields the type uses); history (CSV import from a file or pasted text: Check runs the API's dry run and lists problems by line, Import is offered only for the text that passed; checks for the history start date, holidays in the window, and history days outside a provider's FTE periods; needed vs. covered facility-days per month from the history start, or 12 months back if that is earlier, through the current month); settings (each scoring weight with its unit, a live example in points, its default and an Off marker at 0; save, undo, reset to defaults; the history start date, which can be cleared).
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
    - **Hand edits:** `ScheduleStore.SetProvider` on a host carries the linked slot along when it had the host's old provider (removing the host removes it too); a linked slot held by an NBTP stays. The schedule grid offers, in a linked facility's cell, the host's provider ("with NOR") and the NBTPs, and marks a followed cell "via NOR". Per-provider day counts count a double day once.
    - **History import** accepts a provider at a host and its linked facility on the same day, and checks nothing else about links: history records what happened.

## 5. Solver model sketch

Variables: `x[p,f,d] ∈ {0,1}`, true when provider p covers facility f on day d.

Hard constraints:
- ∀ f, d where f requires coverage on d: Σₚ x[p,f,d] = 1 (each facility covered by exactly one provider); no variables exist for days that don't require coverage
- p is outside their active dates on d → no variables for p on d
- ∀ p, d: Σ_f x[p,f,d] ≤ 1 (one facility per provider per day), except that a linked facility L may be covered together with its host H; a balanced p has x[p,L,d] ≤ x[p,H,d]; and x[p,H,d] ≤ x[p,L,d] + Σ_{NBTP q≠p} x[q,L,d] on days both need coverage (decision 15)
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
- **No-balancing providers are left out:** they have no share, their history doesn't count, and the slots they cover this month are subtracted from the total. That subtraction depends on the schedule, so `Balancing.Targets` takes the month's assignments. In the solver the total is a constant again, because stage 1 has already fixed the NBTPs' slots.
- **Share formula** (over balanced providers only): `share_p = total × w_p / Σw`, where `w_p` = Σ over matching days in the window of the provider's FTE % that day. This covers part-time providers, FTE changes, and providers who join or leave partway through. Shares are rounded to tenths of a day and stored as integers.
- **Cost per rule** = weight × (Σ_p |10·count_p − share_p| + max_p of the same), in tenths of a day. The solver models each |…| and the max exactly, so its objective equals the Evaluator's score even for non-optimal solutions.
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
