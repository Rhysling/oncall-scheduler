-- admin.db: what must survive restoring oncall.db from a snapshot. Users (moved here from oncall.db, whose
-- migration 0010 drops app_user) and the snapshots of oncall.db themselves.
--
-- app_user is as oncall.db's migration 0008 made it; see there. Startup copies existing users over with their ids,
-- password hashes and security stamps, so nobody is signed out by the move.

CREATE TABLE app_user (
    id              INTEGER PRIMARY KEY,
    username        TEXT NOT NULL COLLATE NOCASE UNIQUE,
    name            TEXT NOT NULL,
    email           TEXT COLLATE NOCASE,
    cell_phone      TEXT,
    role            TEXT NOT NULL CHECK (role IN ('Admin', 'Provider')),
    active          INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0, 1)),
    password_hash   TEXT NOT NULL,
    security_stamp  TEXT NOT NULL,
    created_at      TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    updated_at      TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);

CREATE UNIQUE INDEX ux_app_user_email ON app_user (email) WHERE email IS NOT NULL;
CREATE UNIQUE INDEX ux_app_user_cell_phone ON app_user (cell_phone) WHERE cell_phone IS NOT NULL;

-- A copy of oncall.db (made with VACUUM INTO: one consistent file, no -wal). AUTOINCREMENT, so an id is never
-- reused, even after the newest snapshot is deleted. taken is UTC, to the second: 2026-12-07T15:30:00Z.
CREATE TABLE snapshot (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    taken       TEXT NOT NULL,
    note        TEXT NOT NULL CHECK (length(trim(note)) > 0),
    filedata    BLOB NOT NULL
);
