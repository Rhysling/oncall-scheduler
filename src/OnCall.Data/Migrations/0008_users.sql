-- Users who sign in. Replaces the single administrator from configuration, which now only seeds the first user
-- (see the API's startup). An Admin may do everything; a Provider has no permissions yet.
--
-- Email and cell phone are optional, but unique when given, so they can later serve for sign-in and recovery.
-- The phone is stored normalized: digits, with a leading + when it was entered with one.
-- security_stamp changes when the password does; a session carrying an older stamp is ended.
-- Users are deactivated, not deleted, so names in audit trails keep meaning something.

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
