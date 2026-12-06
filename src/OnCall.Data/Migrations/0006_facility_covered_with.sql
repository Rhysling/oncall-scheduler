-- A facility can be covered with another (its host): on each day it needs coverage, a no-balancing provider covers
-- it alone, or else the provider covering the host covers both. One level only, and a host has at most one; the
-- application checks that. Deleting the host removes the link.

ALTER TABLE facility ADD COLUMN covered_with_id INTEGER REFERENCES facility(id) ON DELETE SET NULL
    CHECK (covered_with_id IS NULL OR covered_with_id <> id);
