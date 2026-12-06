using OnCall.Domain;

namespace OnCall.Data;

public enum ScheduleStatus { Draft, Published }

public sealed record ScheduleSlot(int FacilityId, DateOnly Date, int ProviderId, int? BackupProviderId, bool Pinned)
{
    public Assignment ToAssignment() => new(FacilityId, Date, ProviderId);
}

public sealed record ScheduleRow(int Id, int Year, int Month, ScheduleStatus Status, string? Name, string CreatedAt, string? PublishedAt);

public sealed record ScheduleDetail(ScheduleRow Schedule, IReadOnlyList<ScheduleSlot> Slots)
{
    public IReadOnlyList<Assignment> Assignments => Slots.Select(s => s.ToAssignment()).ToList();
}

public sealed record AssignmentChangeRow(
    long Id, int ScheduleId, int FacilityId, DateOnly Date, string Field,
    int? OldProviderId, int? NewProviderId, string ChangedAt, string ChangedBy, string? Reason);

/// <summary>
/// Draft and published schedules. Drafts can be edited freely. Publishing freezes a draft as the month's schedule
/// of record; any later change to a published schedule is written to the append-only audit trail.
/// </summary>
public sealed class ScheduleStore(Db db)
{
    public int CreateDraft(int year, int month, IEnumerable<Assignment> assignments, string? name = null)
    {
        using var s = db.Open();
        s.Begin();
        var id = (int)s.Insert("INSERT INTO schedule (year, month, name) VALUES ($y, $m, $name)", ("$y", year), ("$m", month), ("$name", name));
        foreach (var a in assignments)
        {
            RequireInMonth(year, month, a.Date);
            s.Execute("INSERT INTO schedule_assignment (schedule_id, facility_id, date, provider_id) VALUES ($s, $f, $d, $p)",
                ("$s", id), ("$f", a.FacilityId), ("$d", a.Date), ("$p", a.ProviderId));
        }
        s.Commit();
        return id;
    }

    /// <summary>A new draft copying another schedule's slots (backups and pins included).</summary>
    public int CopyAsDraft(int scheduleId, string? name = null)
    {
        var source = Get(scheduleId) ?? throw new KeyNotFoundException($"No schedule with id {scheduleId}.");
        using var s = db.Open();
        s.Begin();
        var id = (int)s.Insert("INSERT INTO schedule (year, month, name) VALUES ($y, $m, $name)",
            ("$y", source.Schedule.Year), ("$m", source.Schedule.Month), ("$name", name));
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

    public List<ScheduleRow> List(int? year = null, int? month = null)
    {
        using var s = db.Open();
        return s.Query(SelectSchedule + " WHERE ($y IS NULL OR year = $y) AND ($m IS NULL OR month = $m) ORDER BY year, month, id",
            MapSchedule, ("$y", year), ("$m", month));
    }

    public ScheduleDetail? GetPublished(int year, int month)
    {
        using var s = db.Open();
        var id = s.Scalar<long?>("SELECT id FROM schedule WHERE year = $y AND month = $m AND status = 'Published'", ("$y", year), ("$m", month));
        return id is null ? null : Get((int)id);
    }

    /// <summary>
    /// Sets (or with null, removes) the provider for a facility-day. Removing also removes the backup and pin.
    /// Placing a no-balancing provider pins the slot: their rule then requires it (see
    /// <see cref="ScheduleProblem.IsNoBalancingAllowed"/>). On a published schedule the change is audited, and
    /// <paramref name="changedBy"/> is required.
    /// A facility covered with this one (<see cref="Facility.CoveredWithId"/>) follows it: if its slot had the same
    /// provider as this one, it gets the new provider too (or is removed with it), audited the same way.
    /// </summary>
    public void SetProvider(int scheduleId, int facilityId, DateOnly date, int? providerId, string changedBy = "admin", string? reason = null)
    {
        using var s = db.Open();
        s.Begin();
        var schedule = Header(s, scheduleId);
        RequireInMonth(schedule.Year, schedule.Month, date);
        var old = ProviderAt(s, scheduleId, facilityId, date);
        if (old == providerId) { s.Commit(); return; }

        var linked = s.Scalar<long?>("SELECT id FROM facility WHERE covered_with_id = $f", ("$f", facilityId));
        if (linked is not null && old is not null && ProviderAt(s, scheduleId, (int)linked, date) == old)
            Set(s, schedule, (int)linked, date, old, providerId, changedBy, reason);
        Set(s, schedule, facilityId, date, old, providerId, changedBy, reason);
        s.Commit();
    }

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
        if (providerId is not null)
            s.Execute("""
                UPDATE schedule_assignment SET pinned = 1
                WHERE schedule_id = $s AND facility_id = $f AND date = $d
                  AND EXISTS (SELECT 1 FROM provider WHERE id = $p AND no_balancing = 1)
                """, ("$s", scheduleId), ("$f", facilityId), ("$d", date), ("$p", providerId));

        if (schedule.Status == ScheduleStatus.Published)
            Audit(s, scheduleId, facilityId, date, "provider", old, providerId, changedBy, reason);
    }

    /// <summary>Sets or clears the backup for a covered facility-day. Audited on a published schedule.</summary>
    public void SetBackup(int scheduleId, int facilityId, DateOnly date, int? backupProviderId, string changedBy = "admin", string? reason = null)
    {
        using var s = db.Open();
        s.Begin();
        var schedule = Header(s, scheduleId);
        var slot = s.Query("SELECT backup_provider_id FROM schedule_assignment WHERE schedule_id = $s AND facility_id = $f AND date = $d",
            r => r.IntOrNull("backup_provider_id"), ("$s", scheduleId), ("$f", facilityId), ("$d", date));
        if (slot.Count == 0) throw new InvalidOperationException($"No provider is assigned on {date:yyyy-MM-dd}; assign one before a backup.");
        var old = slot[0];
        if (old == backupProviderId) { s.Commit(); return; }

        s.Execute("UPDATE schedule_assignment SET backup_provider_id = $b WHERE schedule_id = $s AND facility_id = $f AND date = $d",
            ("$s", scheduleId), ("$f", facilityId), ("$d", date), ("$b", backupProviderId));
        if (schedule.Status == ScheduleStatus.Published)
            Audit(s, scheduleId, facilityId, date, "backup", old, backupProviderId, changedBy, reason);
        s.Commit();
    }

    /// <summary>Pins or unpins a covered facility-day, so a re-solve of this draft keeps it.</summary>
    public void SetPinned(int scheduleId, int facilityId, DateOnly date, bool pinned)
    {
        using var s = db.Open();
        var rows = s.Execute("UPDATE schedule_assignment SET pinned = $pin WHERE schedule_id = $s AND facility_id = $f AND date = $d",
            ("$s", scheduleId), ("$f", facilityId), ("$d", date), ("$pin", pinned));
        if (rows == 0) throw new InvalidOperationException($"No provider is assigned on {date:yyyy-MM-dd} to pin.");
    }

    /// <summary>Publishes a draft. Fails if the month already has a published schedule.</summary>
    public void Publish(int scheduleId)
    {
        using var s = db.Open();
        s.Begin();
        var schedule = Header(s, scheduleId);
        if (schedule.Status == ScheduleStatus.Published) throw new InvalidOperationException("The schedule is already published.");
        var existing = s.Scalar<long?>("SELECT id FROM schedule WHERE year = $y AND month = $m AND status = 'Published'",
            ("$y", schedule.Year), ("$m", schedule.Month));
        if (existing is not null)
            throw new InvalidOperationException($"{schedule.Year}-{schedule.Month:00} already has a published schedule (id {existing}); edit that one instead.");
        s.Execute("UPDATE schedule SET status = 'Published', published_at = $at WHERE id = $id", ("$id", scheduleId), ("$at", Dates.Now()));
        s.Commit();
    }

    public void Rename(int scheduleId, string? name)
    {
        using var s = db.Open();
        ReferenceStore.RequireOne(s.Execute("UPDATE schedule SET name = $n WHERE id = $id", ("$id", scheduleId), ("$n", name)), "schedule", scheduleId);
    }

    /// <summary>Deletes a draft. The database refuses to delete a published schedule.</summary>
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
            r => new AssignmentChangeRow(r.GetInt64(0), r.Int("schedule_id"), r.Int("facility_id"), r.Date("date"), r.Text("field"),
                r.IntOrNull("old_provider_id"), r.IntOrNull("new_provider_id"), r.Text("changed_at"), r.Text("changed_by"), r.TextOrNull("reason")),
            ("$s", scheduleId));
    }

    private const string SelectSchedule = "SELECT id, year, month, status, name, created_at, published_at FROM schedule";

    private static ScheduleRow MapSchedule(Microsoft.Data.Sqlite.SqliteDataReader r) =>
        new(r.Int("id"), r.Int("year"), r.Int("month"), Enum.Parse<ScheduleStatus>(r.Text("status")),
            r.TextOrNull("name"), r.Text("created_at"), r.TextOrNull("published_at"));

    private static ScheduleRow Header(DbSession s, int scheduleId) =>
        s.Query(SelectSchedule + " WHERE id = $id", MapSchedule, ("$id", scheduleId)).SingleOrDefault()
        ?? throw new KeyNotFoundException($"No schedule with id {scheduleId}.");

    private static void Audit(DbSession s, int scheduleId, int facilityId, DateOnly date, string field,
        int? oldProvider, int? newProvider, string changedBy, string? reason)
    {
        if (string.IsNullOrWhiteSpace(changedBy)) throw new ArgumentException("Changes to a published schedule need a 'changed by'.");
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
