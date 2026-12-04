-- Provider and facility codes are upper case. The app converts codes on entry and edit; this converts any
-- existing ones and makes the database refuse a lower-case code too.
-- (Codes are already unique ignoring case, so upper-casing them can't create a duplicate.)
-- SQLite's upper() converts ASCII letters only, so the trigger checks those; the app upper-cases all letters.

UPDATE provider SET code = upper(code) WHERE code <> upper(code) COLLATE BINARY;
UPDATE facility SET code = upper(code) WHERE code <> upper(code) COLLATE BINARY;

DROP TRIGGER provider_code_insert;
DROP TRIGGER provider_code_update;
DROP TRIGGER facility_code_insert;
DROP TRIGGER facility_code_update;

CREATE TRIGGER provider_code_insert BEFORE INSERT ON provider
WHEN NEW.code IS NULL OR length(trim(NEW.code)) <> length(NEW.code) OR length(NEW.code) NOT BETWEEN 2 AND 5
  OR NEW.code <> upper(NEW.code) COLLATE BINARY
BEGIN SELECT RAISE(ABORT, 'provider code must be 2-5 upper-case characters, without leading or trailing spaces'); END;

CREATE TRIGGER provider_code_update BEFORE UPDATE OF code ON provider
WHEN NEW.code IS NULL OR length(trim(NEW.code)) <> length(NEW.code) OR length(NEW.code) NOT BETWEEN 2 AND 5
  OR NEW.code <> upper(NEW.code) COLLATE BINARY
BEGIN SELECT RAISE(ABORT, 'provider code must be 2-5 upper-case characters, without leading or trailing spaces'); END;

CREATE TRIGGER facility_code_insert BEFORE INSERT ON facility
WHEN NEW.code IS NULL OR length(trim(NEW.code)) <> length(NEW.code) OR length(NEW.code) NOT BETWEEN 2 AND 5
  OR NEW.code <> upper(NEW.code) COLLATE BINARY
BEGIN SELECT RAISE(ABORT, 'facility code must be 2-5 upper-case characters, without leading or trailing spaces'); END;

CREATE TRIGGER facility_code_update BEFORE UPDATE OF code ON facility
WHEN NEW.code IS NULL OR length(trim(NEW.code)) <> length(NEW.code) OR length(NEW.code) NOT BETWEEN 2 AND 5
  OR NEW.code <> upper(NEW.code) COLLATE BINARY
BEGIN SELECT RAISE(ABORT, 'facility code must be 2-5 upper-case characters, without leading or trailing spaces'); END;
