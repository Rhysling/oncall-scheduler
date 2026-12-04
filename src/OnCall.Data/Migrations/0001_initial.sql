-- OnCall Scheduler: initial schema.
-- Dates are ISO 'YYYY-MM-DD' text; timestamps are ISO 8601 UTC text.

CREATE TABLE provider (
    id          INTEGER PRIMARY KEY,
    name        TEXT NOT NULL UNIQUE COLLATE NOCASE,
    notes       TEXT,
    created_at  TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE TABLE facility (
    id           INTEGER PRIMARY KEY,
    name         TEXT NOT NULL UNIQUE COLLATE NOCASE,
    active_from  TEXT,   -- null = no start; outside the range the facility needs no coverage
    active_to    TEXT,   -- null = no end
    notes        TEXT,
    CHECK (active_from IS NULL OR active_to IS NULL OR active_to >= active_from)
);

-- FTE and active dates. A provider with no periods is 100% and always active.
CREATE TABLE fte_period (
    id           INTEGER PRIMARY KEY,
    provider_id  INTEGER NOT NULL REFERENCES provider(id) ON DELETE CASCADE,
    from_date    TEXT NOT NULL,
    to_date      TEXT,   -- null = open-ended
    fte_percent  INTEGER NOT NULL CHECK (fte_percent BETWEEN 0 AND 100),
    CHECK (to_date IS NULL OR to_date >= from_date)
);
CREATE INDEX ix_fte_period_provider ON fte_period (provider_id, from_date);

-- −3 Forbidden … +3 Must. A row overrides any day-of-week rule for that date.
CREATE TABLE date_preference (
    provider_id  INTEGER NOT NULL REFERENCES provider(id) ON DELETE CASCADE,
    date         TEXT NOT NULL,
    value        INTEGER NOT NULL CHECK (value BETWEEN -3 AND 3),
    entered_by   TEXT NOT NULL DEFAULT 'admin',
    updated_at   TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    PRIMARY KEY (provider_id, date)
) WITHOUT ROWID;

-- 0 Cannot … 5 highest. Missing rows mean the default (3).
CREATE TABLE facility_preference (
    provider_id  INTEGER NOT NULL REFERENCES provider(id) ON DELETE CASCADE,
    facility_id  INTEGER NOT NULL REFERENCES facility(id) ON DELETE CASCADE,
    value        INTEGER NOT NULL CHECK (value BETWEEN 0 AND 5),
    entered_by   TEXT NOT NULL DEFAULT 'admin',
    updated_at   TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    PRIMARY KEY (provider_id, facility_id)
) WITHOUT ROWID;

-- Individual dates a facility needs no coverage.
CREATE TABLE facility_closure (
    facility_id  INTEGER NOT NULL REFERENCES facility(id) ON DELETE CASCADE,
    date         TEXT NOT NULL,
    reason       TEXT,
    PRIMARY KEY (facility_id, date)
) WITHOUT ROWID;

-- Observed holidays: Monday–Friday only (%w: 0 = Sunday, 6 = Saturday).
CREATE TABLE holiday (
    date  TEXT PRIMARY KEY CHECK (strftime('%w', date) NOT IN ('0', '6')),
    name  TEXT NOT NULL
);

CREATE TABLE adhoc_rule (
    id          INTEGER PRIMARY KEY,
    rule_type   TEXT NOT NULL CHECK (rule_type IN ('DayOfWeek', 'KeepApart', 'Requires', 'ConsecutiveDays', 'MonthlyLimit')),
    params      TEXT NOT NULL CHECK (json_valid(params)),
    from_date   TEXT,
    to_date     TEXT,
    enabled     INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    note        TEXT,
    created_at  TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    updated_at  TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    CHECK (from_date IS NULL OR to_date IS NULL OR to_date >= from_date)
);

-- Key/value settings: scoring weights (JSON), history start date.
CREATE TABLE setting (
    key    TEXT PRIMARY KEY,
    value  TEXT NOT NULL
);

-- A schedule for one month: any number of drafts, at most one published.
CREATE TABLE schedule (
    id            INTEGER PRIMARY KEY,
    year          INTEGER NOT NULL,
    month         INTEGER NOT NULL CHECK (month BETWEEN 1 AND 12),
    status        TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft', 'Published')),
    name          TEXT,
    created_at    TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    published_at  TEXT,
    CHECK ((status = 'Published') = (published_at IS NOT NULL))
);
CREATE UNIQUE INDEX ux_schedule_one_published ON schedule (year, month) WHERE status = 'Published';

CREATE TRIGGER schedule_published_no_delete BEFORE DELETE ON schedule
WHEN OLD.status = 'Published'
BEGIN SELECT RAISE(ABORT, 'a published schedule cannot be deleted'); END;

CREATE TRIGGER schedule_published_no_unpublish BEFORE UPDATE OF status ON schedule
WHEN OLD.status = 'Published' AND NEW.status <> 'Published'
BEGIN SELECT RAISE(ABORT, 'a published schedule cannot be unpublished'); END;

-- One row per covered facility-day. A missing row means uncovered (allowed in drafts).
CREATE TABLE schedule_assignment (
    schedule_id         INTEGER NOT NULL REFERENCES schedule(id) ON DELETE CASCADE,
    facility_id         INTEGER NOT NULL REFERENCES facility(id),
    date                TEXT NOT NULL,
    provider_id         INTEGER NOT NULL REFERENCES provider(id),
    backup_provider_id  INTEGER REFERENCES provider(id),
    pinned              INTEGER NOT NULL DEFAULT 0 CHECK (pinned IN (0, 1)),
    PRIMARY KEY (schedule_id, facility_id, date),
    CHECK (backup_provider_id IS NULL OR backup_provider_id <> provider_id)
) WITHOUT ROWID;
CREATE INDEX ix_schedule_assignment_provider ON schedule_assignment (provider_id, date);

-- Audit trail of changes to published schedules. Append-only.
CREATE TABLE assignment_change (
    id               INTEGER PRIMARY KEY,
    schedule_id      INTEGER NOT NULL REFERENCES schedule(id),
    facility_id      INTEGER NOT NULL REFERENCES facility(id),
    date             TEXT NOT NULL,
    field            TEXT NOT NULL CHECK (field IN ('provider', 'backup')),
    old_provider_id  INTEGER REFERENCES provider(id),
    new_provider_id  INTEGER REFERENCES provider(id),
    changed_at       TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    changed_by       TEXT NOT NULL,
    reason           TEXT
);
CREATE INDEX ix_assignment_change_schedule ON assignment_change (schedule_id, changed_at);

CREATE TRIGGER assignment_change_no_update BEFORE UPDATE ON assignment_change
BEGIN SELECT RAISE(ABORT, 'assignment_change is append-only'); END;

CREATE TRIGGER assignment_change_no_delete BEFORE DELETE ON assignment_change
BEGIN SELECT RAISE(ABORT, 'assignment_change is append-only'); END;

-- Who actually covered a facility-day, where it differs from (or predates) the published schedule.
-- Pre-go-live history is imported here with source = 'import'.
CREATE TABLE actual_coverage (
    facility_id  INTEGER NOT NULL REFERENCES facility(id),
    date         TEXT NOT NULL,
    provider_id  INTEGER NOT NULL REFERENCES provider(id),
    source       TEXT NOT NULL DEFAULT 'manual' CHECK (source IN ('manual', 'import')),
    note         TEXT,
    recorded_at  TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    PRIMARY KEY (facility_id, date)
) WITHOUT ROWID;

-- Coverage of record: actual coverage where recorded, otherwise the published schedule.
CREATE VIEW coverage_of_record AS
SELECT facility_id, date, provider_id, 'actual' AS source
FROM actual_coverage
UNION ALL
SELECT a.facility_id, a.date, a.provider_id, 'published' AS source
FROM schedule_assignment a
JOIN schedule s ON s.id = a.schedule_id AND s.status = 'Published'
WHERE NOT EXISTS (SELECT 1 FROM actual_coverage c WHERE c.facility_id = a.facility_id AND c.date = a.date);

-- Each solver run: inputs snapshot and settings (to reproduce it), outcome, and the draft it produced.
CREATE TABLE solver_run (
    id              INTEGER PRIMARY KEY,
    year            INTEGER NOT NULL,
    month           INTEGER NOT NULL CHECK (month BETWEEN 1 AND 12),
    started_at      TEXT NOT NULL,
    wall_ms         INTEGER NOT NULL,
    status          TEXT NOT NULL,
    objective       INTEGER,
    best_bound      INTEGER,
    options         TEXT NOT NULL CHECK (json_valid(options)),
    input_snapshot  TEXT NOT NULL CHECK (json_valid(input_snapshot)),
    conflicts       TEXT CHECK (conflicts IS NULL OR json_valid(conflicts)),
    schedule_id     INTEGER REFERENCES schedule(id) ON DELETE SET NULL
);
CREATE INDEX ix_solver_run_month ON solver_run (year, month, started_at);
