-- A facility can be covered on weekends (Fri–Sun) with another (weekend_with_id): on a weekend day no no-balancing
-- provider covers it, the provider at that facility covers both, unless that provider is covering the facility
-- covered with theirs. weekend_fallback_id names the facility whose provider covers it instead when the first one's
-- provider can't (it is closed, or its no-balancing provider isn't allowed here). The application checks the rules
-- that keep a provider to two facilities a day. Deleting either facility removes the link.

ALTER TABLE facility ADD COLUMN weekend_with_id INTEGER REFERENCES facility(id) ON DELETE SET NULL
    CHECK (weekend_with_id IS NULL OR weekend_with_id <> id);
ALTER TABLE facility ADD COLUMN weekend_fallback_id INTEGER REFERENCES facility(id) ON DELETE SET NULL
    CHECK (weekend_fallback_id IS NULL OR weekend_fallback_id <> id);
