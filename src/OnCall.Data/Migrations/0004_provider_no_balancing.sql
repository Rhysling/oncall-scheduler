-- A "no balancing" provider (NBTP) is left out of every balancing rule and is assigned only to slots they have an
-- affirmative preference for (and no negative one), before everyone else. Existing providers are balanced as before.

ALTER TABLE provider ADD COLUMN no_balancing INTEGER NOT NULL DEFAULT 0 CHECK (no_balancing IN (0, 1));
