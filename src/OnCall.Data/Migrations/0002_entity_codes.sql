-- Providers and facilities get a short code: 2–5 characters, required, unique (ignoring case) within each table.
--
-- SQLite can't add a NOT NULL or CHECK column to rows that don't satisfy it yet, so the column is added, existing
-- rows get a code, and the rules are then enforced by a unique index and triggers.

ALTER TABLE provider ADD COLUMN code TEXT COLLATE NOCASE;
ALTER TABLE facility ADD COLUMN code TEXT COLLATE NOCASE;

-- Existing rows: the first three letters and digits of the name, upper case ("Smith, Jane" → "SMI").
-- Where that is too short or shared, P<id> / F<id> instead. Edit them afterwards as needed.
UPDATE provider SET code = upper(substr(replace(replace(replace(replace(name, ' ', ''), ',', ''), '.', ''), '-', ''), 1, 3));
UPDATE provider SET code = 'P' || id
WHERE length(code) < 2
   OR code IN (SELECT code FROM provider GROUP BY code HAVING count(*) > 1);

UPDATE facility SET code = upper(substr(replace(replace(replace(replace(name, ' ', ''), ',', ''), '.', ''), '-', ''), 1, 3));
UPDATE facility SET code = 'F' || id
WHERE length(code) < 2
   OR code IN (SELECT code FROM facility GROUP BY code HAVING count(*) > 1);

CREATE UNIQUE INDEX ux_provider_code ON provider (code);
CREATE UNIQUE INDEX ux_facility_code ON facility (code);

CREATE TRIGGER provider_code_insert BEFORE INSERT ON provider
WHEN NEW.code IS NULL OR length(trim(NEW.code)) <> length(NEW.code) OR length(NEW.code) NOT BETWEEN 2 AND 5
BEGIN SELECT RAISE(ABORT, 'provider code must be 2-5 characters, without leading or trailing spaces'); END;

CREATE TRIGGER provider_code_update BEFORE UPDATE OF code ON provider
WHEN NEW.code IS NULL OR length(trim(NEW.code)) <> length(NEW.code) OR length(NEW.code) NOT BETWEEN 2 AND 5
BEGIN SELECT RAISE(ABORT, 'provider code must be 2-5 characters, without leading or trailing spaces'); END;

CREATE TRIGGER facility_code_insert BEFORE INSERT ON facility
WHEN NEW.code IS NULL OR length(trim(NEW.code)) <> length(NEW.code) OR length(NEW.code) NOT BETWEEN 2 AND 5
BEGIN SELECT RAISE(ABORT, 'facility code must be 2-5 characters, without leading or trailing spaces'); END;

CREATE TRIGGER facility_code_update BEFORE UPDATE OF code ON facility
WHEN NEW.code IS NULL OR length(trim(NEW.code)) <> length(NEW.code) OR length(NEW.code) NOT BETWEEN 2 AND 5
BEGIN SELECT RAISE(ABORT, 'facility code must be 2-5 characters, without leading or trailing spaces'); END;
