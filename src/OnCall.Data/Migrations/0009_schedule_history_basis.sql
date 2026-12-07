-- The history a generated draft was solved against: a fingerprint (HistoryBasis.Of) of the earlier months' coverage
-- of record and the history start date, as the solver loaded them. Publishing a draft requires it to match the
-- history as it is now, so a draft solved before an earlier month was published or edited must be re-solved first.
-- Null for drafts from before this column, which must be re-solved too.
ALTER TABLE schedule ADD COLUMN history_basis TEXT;
