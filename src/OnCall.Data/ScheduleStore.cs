using OnCall.Domain;

namespace OnCall.Data;

/// <summary>
/// Draft: being worked on. Published: the month's schedule. History: a record of past coverage, imported or moved
/// from Published, and not checked against the current rules.
/// </summary>
public enum ScheduleStatus { Draft, Published, History }

public sealed record ScheduleSlot(int FacilityId, DateOnly Date, int ProviderId, int? BackupProviderId, bool Pinned)
{
    public Assignment ToAssignment() => new(FacilityId, Date, ProviderId);
}

public sealed record ScheduleRow(int Id, int Year, int Month, ScheduleStatus Status, string? Name, string CreatedAt, string? PublishedAt,
    string? HistoryAt = null)
{
    /// <summary>Published or History: the month's coverage of record. Changes to it are audited.</summary>
    public bool IsOfRecord => Status != ScheduleStatus.Draft;
}

public sealed record ScheduleDetail(ScheduleRow Schedule, IReadOnlyList<ScheduleSlot> Slots)
{
    public IReadOnlyList<Assignment> Assignments => Slots.Select(s => s.ToAssignment()).ToList();
}

/// <summary>
/// One audit entry. Field "provider" or "backup" changes a facility-day; "import" (rows added by a history import)
/// and "history" (moved to history) are about the whole schedule and have no facility or date.
/// </summary>
public sealed record AssignmentChangeRow(
    long Id, int ScheduleId, int? FacilityId, DateOnly? Date, string Field,
    int? OldProviderId, int? NewProviderId, string ChangedAt, string ChangedBy, string? Reason);

/// <summary>A month a history import added rows to.</summary>
public sealed record ImportedMonth(int Year, int Month, int ScheduleId, bool Created, int Added);

/// <summary>
/// Draft, published and history schedules. Drafts can be edited freely. Publishing makes a draft the month's
/// schedule of record; a published schedule for the current month or earlier can be moved to history. A month has
/// at most one schedule of record (published or history), and a month with one gets no new drafts; drafts that
/// predate it are frozen (read-only, deletable). Every
/// change to a schedule of record is written to the append-only audit trail. Only drafts can be deleted.
/// </summary>
public sealed class ScheduleStore(Db db)
{
    /// <summary>
    /// A new draft. <paramref name="historyBasis"/> is the <see cref="HistoryBasis"/> it was solved against; a draft
    /// without one can't be published when <see cref="Publish"/> is given a basis to check.
    /// </summary>
    public int CreateDraft(int year, int month, IEnumerable<Assignment> assignments, string? name = null, string? historyBasis = null)
    {
        using var s = db.Open();
        s.Begin();
        RequireNoRecord(s, year, month);
        var id = (int)s.Insert("INSERT INTO schedule (year, month, name, history_basis) VALUES ($y, $m, $name, $basis)",
            ("$y", year), ("$m", month), ("$name", name), ("$basis", historyBasis));
        foreach (var a in assignments)
        {
            RequireInMonth(year, month, a.Date);
            s.Execute("INSERT INTO schedule_assignment (schedule_id, facility_id, date, provider_id) VALUES ($s, $f, $d, $p)",
                ("$s", id), ("$f", a.FacilityId), ("$d", a.Date), ("$p", a.ProviderId));
        }
        s.Commit();
        return id;
    }

    /// <summary>A new draft copying another schedule's slots (backups and pins included) and its history basis.</summary>
    public int CopyAsDraft(int scheduleId, string? name = null)
    {
        var source = Get(scheduleId) ?? throw new KeyNotFoundException($"No schedule with id {scheduleId}.");
        using var s = db.Open();
        s.Begin();
        RequireNoRecord(s, source.Schedule.Year, source.Schedule.Month);
        var id = (int)s.Insert("""
            INSERT INTO schedule (year, month, name, history_basis)
            SELECT year, month, $name, history_basis FROM schedule WHERE id = $old
            """, ("$old", scheduleId), ("$name", name));
        s.Execute("""
            INSERT INTO schedule_assignment (schedule_id, facility_id, date, provider_id, backup_provider_id, pinned)
            SELECT $new, facility_id, date, provider_id, backup_provider_id, pinned FROM schedule_assignment WHERE schedule_id = $old
            """, ("$new", id), ("$old", scheduleId));
        s.Commit();
        return id;
    }

    public ScheduleDetail? Get(int id)
    {
        using var s = db.Open();
        var row = s.Query(SelectSchedule + " WHERE id = $id", MapSchedule, ("$id", id)).SingleOrDefault();
        if (row is null) return null;
        var slots = s.Query("""
            SELECT facility_id, date, provider_id, backup_provider_id, pinned FROM schedule_assignment
            WHERE schedule_id = $id ORDER BY date, facility_id
            """,
            r => new ScheduleSlot(r.Int("facility_id"), r.Date("date"), r.Int("provider_id"), r.IntOrNull("backup_provider_id"), r.Bool("pinned")),
            ("$id", id));
        return new ScheduleDetail(row, slots);
    }

    /// <summary>Schedules, optionally for one year or month, newest first.</summary>
    public List<ScheduleRow> List(int? year = null, int? month = null)
    {
        using var s = db.Open();
        return s.Query(SelectSchedule + " WHERE ($y IS NULL OR year = $y) AND ($m IS NULL OR month = $m) ORDER BY created_at DESC, id DESC",
            MapSchedule, ("$y", year), ("$m", month));
    }

    /// <summary>The month's schedule of record (published or history), if any.</summary>
    public ScheduleDetail? GetOfRecord(int year, int month)
    {
        using var s = db.Open();
        var id = OfRecordId(s, year, month);
        return id is null ? null : Get(id.Value);
    }

    /// <summary>
    /// Sets (or with null, removes) the provider for a facility-day. Removing also removes the backup and pin.
    /// Placing a no-balancing provider pins the slot (not in history, which has no pins): their rule then requires
    /// it (see <see cref="ScheduleProblem.IsNoBalancingAllowed"/>). On a published or history schedule the change is
    /// audited, and <paramref name="changedBy"/> is required.
    /// A facility covered with this one (<see cref="Facility.CoveredWithId"/>) follows it: if its slot had the same
    /// provider as this one, it gets the new provider too (or is removed with it), audited the same way. This does
    /// not apply on a history schedule (a Calendar), which is a record of what actually happened: each facility is
    /// edited independently, even linked ones, since the two could really have been covered by different providers.
    /// On weekend days, weekend-covered facilities follow their partners too (<see cref="FollowOnWeekend"/>).
    /// </summary>
    public void SetProvider(int scheduleId, int facilityId, DateOnly date, int? providerId, string changedBy = "admin", string? reason = null)
    {
        using var s = db.Open();
        s.Begin();
        var schedule = Header(s, scheduleId);
        RequireNotSuperseded(s, schedule);
        RequireInMonth(schedule.Year, schedule.Month, date);
        var old = ProviderAt(s, scheduleId, facilityId, date);
        if (old == providerId) { s.Commit(); return; }

        var follows = schedule.Status != ScheduleStatus.History;
        if (follows)
        {
            var linked = s.Scalar<long?>("SELECT id FROM facility WHERE covered_with_id = $f", ("$f", facilityId));
            if (linked is not null && old is not null && ProviderAt(s, scheduleId, (int)linked, date) == old)
                Set(s, schedule, (int)linked, date, old, providerId, changedBy, reason);
        }
        Set(s, schedule, facilityId, date, old, providerId, changedBy, reason);
        if (follows && CalendarRules.IsWeekend(date)) FollowOnWeekend(s, schedule, facilityId, date, old, changedBy, reason);
        s.Commit();
    }

    /// <summary>
    /// The weekend-covered facilities' part of <see cref="SetProvider"/> (<see cref="Facility.WeekendWithId"/>), on a
    /// weekend day, after facility <paramref name="facilityId"/> (and the facility linked to it) went from
    /// <paramref name="old"/> to a new provider. Each weekend-covered facility W whose weekend-with facility F, F's
    /// everyday partner P (its host or the facility linked to it), or fallback B is the edited one, is re-paired:
    /// <list type="bullet">
    /// <item>if F's provider covers F alone (not P too), W gets F's provider, unless they have Cannot at W and B has a
    /// provider;</item>
    /// <item>otherwise W gets B's provider;</item>
    /// <item>with neither, W is left alone, unless it had the edited facility's old provider (it was following it),
    /// in which case it is cleared.</item>
    /// </list>
    /// A no-balancing provider covering W on their own (at neither F nor B) is left in place. Other eligibility (B's
    /// provider's Cannot, a no-balancing provider's preferences) isn't checked here: the score reports a pairing that
    /// breaks it.
    /// </summary>
    private static void FollowOnWeekend(DbSession s, ScheduleRow schedule, int facilityId, DateOnly date, int? old,
        string changedBy, string? reason)
    {
        var scheduleId = schedule.Id;
        var related = s.Query("""
            SELECT w.id AS w, w.weekend_with_id AS f, w.weekend_fallback_id AS b,
                   COALESCE(fw.covered_with_id, (SELECT l.id FROM facility l WHERE l.covered_with_id = fw.id)) AS p
            FROM facility w JOIN facility fw ON fw.id = w.weekend_with_id
            """,
            r => (W: r.Int("w"), F: r.Int("f"), B: r.IntOrNull("b"), P: r.IntOrNull("p")))
            .Where(t => t.F == facilityId || t.B == facilityId || t.P == facilityId)
            .ToList();

        foreach (var (w, f, b, p) in related)
        {
            var atW = ProviderAt(s, scheduleId, w, date);
            if (atW is null) continue; // W needs no coverage, or is left empty for the user
            var atF = ProviderAt(s, scheduleId, f, date);
            var atB = b is { } bi ? ProviderAt(s, scheduleId, bi, date) : null;
            if (IsNoBalancing(s, atW.Value) && atW != atF && atW != atB && atW != old) continue;

            var fAlone = atF is not null && (p is not { } pi || ProviderAt(s, scheduleId, pi, date) != atF);
            var target = fAlone && (atB is null || !IsCannot(s, atF!.Value, w)) ? atF : atB;
            if (target is null && atW == old) Set(s, schedule, w, date, atW, null, changedBy, reason);
            else if (target is not null && target != atW) Set(s, schedule, w, date, atW, target, changedBy, reason);
        }
    }

    private static bool IsCannot(DbSession s, int providerId, int facilityId) =>
        s.Scalar<long?>("SELECT value FROM facility_preference WHERE provider_id = $p AND facility_id = $f",
            ("$p", providerId), ("$f", facilityId)) == FacilityPreference.Cannot;

    private static bool IsNoBalancing(DbSession s, int providerId) =>
        s.Scalar<long?>("SELECT no_balancing FROM provider WHERE id = $p", ("$p", providerId)) == 1;

    private static int? ProviderAt(DbSession s, int scheduleId, int facilityId, DateOnly date) =>
        (int?)s.Scalar<long?>("SELECT provider_id FROM schedule_assignment WHERE schedule_id = $s AND facility_id = $f AND date = $d",
            ("$s", scheduleId), ("$f", facilityId), ("$d", date));

    private static void Set(DbSession s, ScheduleRow schedule, int facilityId, DateOnly date, int? old, int? providerId,
        string changedBy, string? reason)
    {
        var scheduleId = schedule.Id;

        if (providerId is null)
            s.Execute("DELETE FROM schedule_assignment WHERE schedule_id = $s AND facility_id = $f AND date = $d",
                ("$s", scheduleId), ("$f", facilityId), ("$d", date));
        else
            s.Execute("""
                INSERT INTO schedule_assignment (schedule_id, facility_id, date, provider_id) VALUES ($s, $f, $d, $p)
                ON CONFLICT (schedule_id, facility_id, date) DO UPDATE SET provider_id = excluded.provider_id,
                    backup_provider_id = CASE WHEN backup_provider_id = excluded.provider_id THEN NULL ELSE backup_provider_id END
                """, ("$s", scheduleId), ("$f", facilityId), ("$d", date), ("$p", providerId));
        if (providerId is not null && schedule.Status != ScheduleStatus.History)
            s.Execute("""
                UPDATE schedule_assignment SET pinned = 1
                WHERE schedule_id = $s AND facility_id = $f AND date = $d
                  AND EXISTS (SELECT 1 FROM provider WHERE id = $p AND no_balancing = 1)
                """, ("$s", scheduleId), ("$f", facilityId), ("$d", date), ("$p", providerId));

        if (schedule.IsOfRecord)
            Audit(s, scheduleId, facilityId, date, "provider", old, providerId, changedBy, reason);
    }

    /// <summary>Sets or clears the backup for a covered facility-day. Audited on a published or history schedule.</summary>
    public void SetBackup(int scheduleId, int facilityId, DateOnly date, int? backupProviderId, string changedBy = "admin", string? reason = null)
    {
        using var s = db.Open();
        s.Begin();
        var schedule = Header(s, scheduleId);
        RequireNotSuperseded(s, schedule);
        var slot = s.Query("SELECT backup_provider_id FROM schedule_assignment WHERE schedule_id = $s AND facility_id = $f AND date = $d",
            r => r.IntOrNull("backup_provider_id"), ("$s", scheduleId), ("$f", facilityId), ("$d", date));
        if (slot.Count == 0) throw new InvalidOperationException($"No provider is assigned on {date:yyyy-MM-dd}; assign one before a backup.");
        var old = slot[0];
        if (old == backupProviderId) { s.Commit(); return; }

        s.Execute("UPDATE schedule_assignment SET backup_provider_id = $b WHERE schedule_id = $s AND facility_id = $f AND date = $d",
            ("$s", scheduleId), ("$f", facilityId), ("$d", date), ("$b", backupProviderId));
        if (schedule.IsOfRecord)
            Audit(s, scheduleId, facilityId, date, "backup", old, backupProviderId, changedBy, reason);
        s.Commit();
    }

    /// <summary>Pins or unpins a covered facility-day, so a re-solve of this draft keeps it. History has no pins.</summary>
    public void SetPinned(int scheduleId, int facilityId, DateOnly date, bool pinned)
    {
        using var s = db.Open();
        var schedule = Header(s, scheduleId);
        if (schedule.Status == ScheduleStatus.History)
            throw new InvalidOperationException("A history schedule has no pins: it is never re-solved.");
        RequireNotSuperseded(s, schedule);
        var rows = s.Execute("UPDATE schedule_assignment SET pinned = $pin WHERE schedule_id = $s AND facility_id = $f AND date = $d",
            ("$s", scheduleId), ("$f", facilityId), ("$d", date), ("$pin", pinned));
        if (rows == 0) throw new InvalidOperationException($"No provider is assigned on {date:yyyy-MM-dd} to pin.");
    }

    /// <summary>The <see cref="HistoryBasis"/> a schedule was solved against, or null if none was recorded.</summary>
    public string? HistoryBasisOf(int scheduleId)
    {
        using var s = db.Open();
        Header(s, scheduleId);
        return s.Scalar<string?>("SELECT history_basis FROM schedule WHERE id = $id", ("$id", scheduleId));
    }

    /// <summary>
    /// Publishes a draft. Fails if the month already has a published or history schedule, or an earlier month
    /// (from the first month with any schedule) has none. When <paramref name="currentHistoryBasis"/> is given (the
    /// API always gives it), it also fails unless the draft was solved against that same history, so a draft must be
    /// re-solved after the earlier months it used change: a draft it used edited or replaced by another, or a
    /// published or history month edited or imported into.
    /// </summary>
    public void Publish(int scheduleId, string? currentHistoryBasis = null)
    {
        using var s = db.Open();
        s.Begin();
        var schedule = Header(s, scheduleId);
        if (schedule.Status != ScheduleStatus.Draft) throw new InvalidOperationException($"The schedule is already {Describe(schedule.Status)}.");
        RequireNoHistory(s, schedule.Year, schedule.Month);
        var existing = OfRecordId(s, schedule.Year, schedule.Month);
        if (existing is not null)
            throw new InvalidOperationException($"{schedule.Year}-{schedule.Month:00} already has a published schedule (id {existing}); edit that one instead.");
        if (EarlierMonthsWithout(s, schedule.Year, schedule.Month, "'Published', 'History'") is { Length: > 0 } unpublished)
            throw new InvalidOperationException(
                $"Earlier months must be published or history first; {unpublished} {(unpublished.Contains(',') ? "aren't" : "isn't")} yet.");
        if (currentHistoryBasis is not null)
        {
            var basis = s.Scalar<string?>("SELECT history_basis FROM schedule WHERE id = $id", ("$id", scheduleId));
            if (basis is null)
                throw new InvalidOperationException(
                    "This draft doesn't record the history it was solved against (it was made before that was kept). Re-solve it, then publish the new draft.");
            if (basis != currentHistoryBasis)
                throw new InvalidOperationException(
                    "Earlier months' schedules have changed since this draft was solved, so it's out of date. Re-solve it, then publish the new draft.");
        }
        s.Execute("UPDATE schedule SET status = 'Published', published_at = $at WHERE id = $id", ("$id", scheduleId), ("$at", Dates.Now()));
        s.Commit();
    }

    /// <summary>
    /// Moves a published schedule for the current month or earlier to history: from then on it isn't checked
    /// against the rules, its pins are cleared, and edits go on being audited in the same trail. It can't be undone.
    /// Every earlier month, from the first month with any schedule, must already be history.
    /// </summary>
    public void MoveToHistory(int scheduleId, DateOnly today, string changedBy = "admin", string? reason = null)
    {
        using var s = db.Open();
        s.Begin();
        var schedule = Header(s, scheduleId);
        if (schedule.Status != ScheduleStatus.Published)
            throw new InvalidOperationException(schedule.Status == ScheduleStatus.History
                ? "The schedule is already history."
                : "Only a published schedule can be moved to history.");
        if (new DateOnly(schedule.Year, schedule.Month, 1) > new DateOnly(today.Year, today.Month, 1))
            throw new InvalidOperationException($"{schedule.Year}-{schedule.Month:00} is a future month; only the current month or earlier can be moved to history.");
        if (EarlierMonthsWithout(s, schedule.Year, schedule.Month, "'History'") is { Length: > 0 } notHistory)
            throw new InvalidOperationException(
                $"Earlier months must be moved to history first; {notHistory} {(notHistory.Contains(',') ? "aren't" : "isn't")} history yet.");
        s.Execute("UPDATE schedule SET status = 'History', history_at = $at WHERE id = $id", ("$id", scheduleId), ("$at", Dates.Now()));
        s.Execute("UPDATE schedule_assignment SET pinned = 0 WHERE schedule_id = $id", ("$id", scheduleId));
        Audit(s, scheduleId, null, null, "history", null, null, changedBy, reason);
        s.Commit();
    }

    /// <summary>
    /// Adds imported history, in one transaction: each month's rows go to its history schedule, created if the month
    /// has none (drafts for the month are left alone). A row the history already has is skipped. Fails, importing
    /// nothing, if a month has a published schedule, or a row gives a facility-day already in history a different
    /// provider. Each schedule that gains rows gets one "import" audit entry. Nothing else is checked here: the API
    /// checks the file first (see HistoryCsv).
    /// </summary>
    public List<ImportedMonth> ImportHistory(IEnumerable<Assignment> rows, string changedBy = "admin")
    {
        using var s = db.Open();
        s.Begin();
        var result = new List<ImportedMonth>();
        foreach (var month in rows.GroupBy(r => (r.Date.Year, r.Date.Month)).OrderBy(g => g.Key))
        {
            var (year, m) = month.Key;
            var existing = OfRecordId(s, year, m);
            var created = existing is null;
            int id;
            if (existing is { } e)
            {
                if (Header(s, e).Status != ScheduleStatus.History)
                    throw new InvalidOperationException($"{year}-{m:00} has a published schedule (id {e}); history can't be imported into it.");
                id = e;
            }
            else
                id = (int)s.Insert("INSERT INTO schedule (year, month, status, name, history_at) VALUES ($y, $m, 'History', 'Imported history', $at)",
                    ("$y", year), ("$m", m), ("$at", Dates.Now()));

            var added = 0;
            foreach (var a in month)
            {
                var current = ProviderAt(s, id, a.FacilityId, a.Date);
                if (current == a.ProviderId) continue;
                if (current is not null)
                    throw new InvalidOperationException($"Facility {a.FacilityId} on {a.Date:yyyy-MM-dd} already has a different provider in history.");
                s.Execute("INSERT INTO schedule_assignment (schedule_id, facility_id, date, provider_id) VALUES ($s, $f, $d, $p)",
                    ("$s", id), ("$f", a.FacilityId), ("$d", a.Date), ("$p", a.ProviderId));
                added++;
            }
            if (added > 0)
                Audit(s, id, null, null, "import", null, null, changedBy, $"Imported {added} row{(added == 1 ? "" : "s")}");
            result.Add(new ImportedMonth(year, m, id, created, added));
        }
        s.Commit();
        return result;
    }

    public void Rename(int scheduleId, string? name)
    {
        using var s = db.Open();
        RequireNotSuperseded(s, Header(s, scheduleId));
        ReferenceStore.RequireOne(s.Execute("UPDATE schedule SET name = $n WHERE id = $id", ("$id", scheduleId), ("$n", name)), "schedule", scheduleId);
    }

    /// <summary>Deletes a draft. The database refuses to delete a published or history schedule.</summary>
    public void DeleteDraft(int scheduleId)
    {
        using var s = db.Open();
        ReferenceStore.RequireOne(s.Execute("DELETE FROM schedule WHERE id = $id", ("$id", scheduleId)), "schedule", scheduleId);
    }

    public List<AssignmentChangeRow> AuditTrail(int scheduleId)
    {
        using var s = db.Open();
        return s.Query("""
            SELECT id, schedule_id, facility_id, date, field, old_provider_id, new_provider_id, changed_at, changed_by, reason
            FROM assignment_change WHERE schedule_id = $s ORDER BY id
            """,
            r => new AssignmentChangeRow(r.GetInt64(0), r.Int("schedule_id"), r.IntOrNull("facility_id"), r.DateOrNull("date"), r.Text("field"),
                r.IntOrNull("old_provider_id"), r.IntOrNull("new_provider_id"), r.Text("changed_at"), r.Text("changed_by"), r.TextOrNull("reason")),
            ("$s", scheduleId));
    }

    private const string SelectSchedule = "SELECT id, year, month, status, name, created_at, published_at, history_at FROM schedule";

    private static ScheduleRow MapSchedule(Microsoft.Data.Sqlite.SqliteDataReader r) =>
        new(r.Int("id"), r.Int("year"), r.Int("month"), Enum.Parse<ScheduleStatus>(r.Text("status")),
            r.TextOrNull("name"), r.Text("created_at"), r.TextOrNull("published_at"), r.TextOrNull("history_at"));

    private static int? OfRecordId(DbSession s, int year, int month) =>
        (int?)s.Scalar<long?>("SELECT id FROM schedule WHERE year = $y AND month = $m AND status IN ('Published', 'History')",
            ("$y", year), ("$m", month));

    /// <summary>A month recorded as history is done: no new drafts, nothing to publish.</summary>
    private static void RequireNoHistory(DbSession s, int year, int month)
    {
        var id = s.Scalar<long?>("SELECT id FROM schedule WHERE year = $y AND month = $m AND status = 'History'", ("$y", year), ("$m", month));
        if (id is not null)
            throw new InvalidOperationException($"{year}-{month:00} is recorded as history (schedule id {id}); it can't get a new draft or be published.");
    }

    /// <summary>A month with a schedule of record (published or history) gets no new drafts: its schedule is edited in place.</summary>
    private static void RequireNoRecord(DbSession s, int year, int month)
    {
        RequireNoHistory(s, year, month);
        if (OfRecordId(s, year, month) is { } id)
            throw new InvalidOperationException($"{year}-{month:00} already has a published schedule (id {id}); it can't get a new draft. Edit that schedule instead.");
    }

    /// <summary>
    /// The id of the published or history schedule that makes this draft pointless, if the month has one: a draft
    /// left over from before the month was published. It can only be deleted. Null for a schedule of record, and for
    /// a draft in a month with none.
    /// </summary>
    public int? SupersededBy(int scheduleId)
    {
        using var s = db.Open();
        return SupersededBy(s, Header(s, scheduleId));
    }

    private static int? SupersededBy(DbSession s, ScheduleRow schedule) =>
        schedule.Status == ScheduleStatus.Draft ? OfRecordId(s, schedule.Year, schedule.Month) : null;

    private static void RequireNotSuperseded(DbSession s, ScheduleRow schedule)
    {
        if (SupersededBy(s, schedule) is { } id)
            throw new InvalidOperationException(
                $"{schedule.Year}-{schedule.Month:00} already has a published schedule (id {id}), so this draft is read-only; it can only be deleted. Edit the published schedule instead.");
    }

    /// <summary>
    /// The ids of the schedule each month is solved against: its schedule of record, or, with none, its latest draft
    /// (highest id, i.e. the most recently created). One per month that has any schedule.
    /// </summary>
    internal const string SolvingSourceIdsSql = """
        SELECT COALESCE(
            (SELECT r.id FROM schedule r WHERE r.year = m.year AND r.month = m.month AND r.status IN ('Published', 'History')),
            (SELECT MAX(d.id) FROM schedule d WHERE d.year = m.year AND d.month = m.month AND d.status = 'Draft'))
        FROM (SELECT DISTINCT year, month FROM schedule) m
        """;

    /// <summary>
    /// The months before this one whose latest draft stands in for a schedule of record when this month is solved
    /// (see <see cref="CoverageStore.CoverageForSolving"/>), oldest first.
    /// </summary>
    public List<ScheduleRow> DraftsUsedBefore(int year, int month)
    {
        using var s = db.Open();
        return s.Query($"""
            {SelectSchedule} WHERE id IN ({SolvingSourceIdsSql}) AND status = 'Draft' AND year * 12 + month < $target
            ORDER BY year, month
            """, MapSchedule, ("$target", year * 12 + month));
    }

    /// <summary>
    /// The months before this one, from the first month that has any schedule, with no schedule at all (not even a
    /// draft), as "yyyy-MM". A month can't be generated while there are any.
    /// </summary>
    public List<string> EmptyMonthsBefore(int year, int month)
    {
        using var s = db.Open();
        return MonthsWithout(s, year, month, "'Draft', 'Published', 'History'");
    }

    /// <summary>
    /// The months before this one, from the first month that has any schedule, with no schedule having one of
    /// <paramref name="statuses"/> (a SQL list of status literals), as "2026-01, 2026-02", or "" if none. A month with
    /// no schedule at all counts (a gap); leftover drafts in a month that has one don't.
    /// </summary>
    private static string EarlierMonthsWithout(DbSession s, int year, int month, string statuses) =>
        string.Join(", ", MonthsWithout(s, year, month, statuses));

    private static List<string> MonthsWithout(DbSession s, int year, int month, string statuses)
    {
        var target = year * 12 + month - 1; // months counted from year 0, January = 0
        var first = s.Scalar<long?>("SELECT MIN(year * 12 + month - 1) FROM schedule");
        if (first is null || first >= target) return [];
        var done = s.Query($"SELECT DISTINCT year * 12 + month - 1 AS m FROM schedule WHERE status IN ({statuses})",
            r => r.Int("m")).ToHashSet();
        return Enumerable.Range((int)first, target - (int)first)
            .Where(m => !done.Contains(m))
            .Select(m => $"{m / 12}-{m % 12 + 1:00}")
            .ToList();
    }

    private static string Describe(ScheduleStatus status) => status == ScheduleStatus.History ? "history" : "published";

    private static ScheduleRow Header(DbSession s, int scheduleId) =>
        s.Query(SelectSchedule + " WHERE id = $id", MapSchedule, ("$id", scheduleId)).SingleOrDefault()
        ?? throw new KeyNotFoundException($"No schedule with id {scheduleId}.");

    private static void Audit(DbSession s, int scheduleId, int? facilityId, DateOnly? date, string field,
        int? oldProvider, int? newProvider, string changedBy, string? reason)
    {
        if (string.IsNullOrWhiteSpace(changedBy)) throw new ArgumentException("Changes to a published or history schedule need a 'changed by'.");
        s.Execute("""
            INSERT INTO assignment_change (schedule_id, facility_id, date, field, old_provider_id, new_provider_id, changed_at, changed_by, reason)
            VALUES ($s, $f, $d, $field, $old, $new, $at, $by, $reason)
            """, ("$s", scheduleId), ("$f", facilityId), ("$d", date), ("$field", field), ("$old", oldProvider), ("$new", newProvider),
            ("$at", Dates.Now()), ("$by", changedBy), ("$reason", reason));
    }

    private static void RequireInMonth(int year, int month, DateOnly date)
    {
        if (date.Year != year || date.Month != month)
            throw new ArgumentException($"{date:yyyy-MM-dd} is not in {year}-{month:00}.");
    }
}
