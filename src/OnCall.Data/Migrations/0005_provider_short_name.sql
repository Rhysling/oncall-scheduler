-- A provider's code becomes its short name: 2–12 characters, required, unique ignoring case, and kept in the case
-- it was typed (no longer upper case only). Existing codes carry over unchanged. Facility codes are not affected.

DROP TRIGGER provider_code_insert;
DROP TRIGGER provider_code_update;
DROP INDEX ux_provider_code;

ALTER TABLE provider RENAME COLUMN code TO short_name;

CREATE UNIQUE INDEX ux_provider_short_name ON provider (short_name);

CREATE TRIGGER provider_short_name_insert BEFORE INSERT ON provider
WHEN NEW.short_name IS NULL OR length(trim(NEW.short_name)) <> length(NEW.short_name)
  OR length(NEW.short_name) NOT BETWEEN 2 AND 12
BEGIN SELECT RAISE(ABORT, 'provider short name must be 2-12 characters, without leading or trailing spaces'); END;

CREATE TRIGGER provider_short_name_update BEFORE UPDATE OF short_name ON provider
WHEN NEW.short_name IS NULL OR length(trim(NEW.short_name)) <> length(NEW.short_name)
  OR length(NEW.short_name) NOT BETWEEN 2 AND 12
BEGIN SELECT RAISE(ABORT, 'provider short name must be 2-12 characters, without leading or trailing spaces'); END;
