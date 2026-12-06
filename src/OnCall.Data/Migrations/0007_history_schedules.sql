-- History schedules: a third status, for a record of past coverage that is not checked against the current rules.
-- A month has at most one schedule of record: Published or History. History comes from an import, or from a
-- published schedule moved to history (current month or older). Neither status changes back, and only drafts can
-- be deleted.
--
-- Imported history used to live in actual_coverage; it becomes History schedules, one per month, and the table
-- goes: a History schedule, edited with an audit trail, records what really happened.
--
-- The tables are rebuilt (SQLite can't change a CHECK in place). The migrator runs this with foreign keys off,
-- so dropping the old tables leaves their children alone, and checks the keys before committing.

DROP VIEW coverage_of_record;

-- Actual coverage in a month that has a published schedule has no place to go: stop, to be resolved by hand.
CREATE TEMP TABLE migration_0007_guard (
    actual_rows_in_published_months INTEGER
        CONSTRAINT actual_coverage_overlaps_a_published_schedule CHECK (actual_rows_in_published_months = 0)
);
INSERT INTO migration_0007_guard
SELECT COUNT(*) FROM actual_coverage c
WHERE EXISTS (SELECT 1 FROM schedule s WHERE s.status = 'Published'
              AND s.year = CAST(substr(c.date, 1, 4) AS INTEGER) AND s.month = CAST(substr(c.date, 6, 2) AS INTEGER));
DROP TABLE migration_0007_guard;

CREATE TABLE schedule_new (
    id            INTEGER PRIMARY KEY,
    year          INTEGER NOT NULL,
    month         INTEGER NOT NULL CHECK (month BETWEEN 1 AND 12),
    status        TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft', 'Published', 'History')),
    name          TEXT,
    created_at    TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    published_at  TEXT,
    history_at    TEXT,
    CHECK (status <> 'Draft' OR published_at IS NULL),
    CHECK (status <> 'Published' OR published_at IS NOT NULL),
    CHECK ((status = 'History') = (history_at IS NOT NULL))
);
INSERT INTO schedule_new (id, year, month, status, name, created_at, published_at)
SELECT id, year, month, status, name, created_at, published_at FROM schedule;
DROP TABLE schedule;
ALTER TABLE schedule_new RENAME TO schedule;

CREATE UNIQUE INDEX ux_schedule_one_of_record ON schedule (year, month) WHERE status IN ('Published', 'History');

CREATE TRIGGER schedule_only_drafts_deleted BEFORE DELETE ON schedule
WHEN OLD.status <> 'Draft'
BEGIN SELECT RAISE(ABORT, 'only a draft schedule can be deleted'); END;

CREATE TRIGGER schedule_status_forward_only BEFORE UPDATE OF status ON schedule
WHEN OLD.status <> NEW.status
 AND NOT ((OLD.status = 'Draft' AND NEW.status = 'Published') OR (OLD.status = 'Published' AND NEW.status = 'History'))
BEGIN SELECT RAISE(ABORT, 'a schedule can only go from draft to published, or from published to history'); END;

-- The audit trail also records events for a whole schedule (an import, the move to history): no facility or date.
CREATE TABLE assignment_change_new (
    id               INTEGER PRIMARY KEY,
    schedule_id      INTEGER NOT NULL REFERENCES schedule(id),
    facility_id      INTEGER REFERENCES facility(id),
    date             TEXT,
    field            TEXT NOT NULL CHECK (field IN ('provider', 'backup', 'import', 'history')),
    old_provider_id  INTEGER REFERENCES provider(id),
    new_provider_id  INTEGER REFERENCES provider(id),
    changed_at       TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    changed_by       TEXT NOT NULL,
    reason           TEXT,
    CHECK ((field IN ('provider', 'backup')) = (facility_id IS NOT NULL AND date IS NOT NULL))
);
INSERT INTO assignment_change_new SELECT * FROM assignment_change;
DROP TABLE assignment_change;
ALTER TABLE assignment_change_new RENAME TO assignment_change;
CREATE INDEX ix_assignment_change_schedule ON assignment_change (schedule_id, changed_at);

CREATE TRIGGER assignment_change_no_update BEFORE UPDATE ON assignment_change
BEGIN SELECT RAISE(ABORT, 'assignment_change is append-only'); END;

CREATE TRIGGER assignment_change_no_delete BEFORE DELETE ON assignment_change
BEGIN SELECT RAISE(ABORT, 'assignment_change is append-only'); END;

-- Existing actual coverage → one History schedule per month.
INSERT INTO schedule (year, month, status, name, history_at)
SELECT DISTINCT CAST(substr(date, 1, 4) AS INTEGER), CAST(substr(date, 6, 2) AS INTEGER), 'History', 'Imported history',
       strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
FROM actual_coverage;

INSERT INTO schedule_assignment (schedule_id, facility_id, date, provider_id)
SELECT s.id, c.facility_id, c.date, c.provider_id
FROM actual_coverage c
JOIN schedule s ON s.status = 'History'
 AND s.year = CAST(substr(c.date, 1, 4) AS INTEGER) AND s.month = CAST(substr(c.date, 6, 2) AS INTEGER);

INSERT INTO assignment_change (schedule_id, field, changed_by, reason)
SELECT s.id, 'import', 'migration', 'Moved ' || COUNT(*) || ' rows from imported coverage'
FROM schedule s JOIN schedule_assignment a ON a.schedule_id = s.id
WHERE s.status = 'History'
GROUP BY s.id;

DROP TABLE actual_coverage;

-- Coverage of record: the published or history schedule of each month.
CREATE VIEW coverage_of_record AS
SELECT a.facility_id, a.date, a.provider_id
FROM schedule_assignment a
JOIN schedule s ON s.id = a.schedule_id AND s.status IN ('Published', 'History');
