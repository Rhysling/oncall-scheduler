using OnCall.Domain;

namespace OnCall.Data;

public sealed record ProviderRow(int Id, string Name, string? Notes);

public sealed record FacilityRow(int Id, string Name, DateOnly? ActiveFrom, DateOnly? ActiveTo, string? Notes)
{
    public bool IsActiveOn(DateOnly d) => (ActiveFrom is null || d >= ActiveFrom) && (ActiveTo is null || d <= ActiveTo);
}

public sealed record HolidayRow(DateOnly Date, string Name);

public sealed record ClosureRow(int FacilityId, DateOnly Date, string? Reason);

/// <summary>Providers, facilities, FTE periods, holidays and facility closures.</summary>
public sealed class ReferenceStore(Db db)
{
    // ---- Providers ----

    public int AddProvider(string name, string? notes = null)
    {
        using var s = db.Open();
        return (int)s.Insert("INSERT INTO provider (name, notes) VALUES ($name, $notes)", ("$name", name), ("$notes", notes));
    }

    public void UpdateProvider(ProviderRow p)
    {
        using var s = db.Open();
        RequireOne(s.Execute("UPDATE provider SET name = $name, notes = $notes WHERE id = $id",
            ("$id", p.Id), ("$name", p.Name), ("$notes", p.Notes)), "provider", p.Id);
    }

    /// <summary>Fails (foreign key) if the provider appears in any schedule, coverage record or audit row.</summary>
    public void DeleteProvider(int id)
    {
        using var s = db.Open();
        RequireOne(s.Execute("DELETE FROM provider WHERE id = $id", ("$id", id)), "provider", id);
    }

    public List<ProviderRow> Providers()
    {
        using var s = db.Open();
        return s.Query("SELECT id, name, notes FROM provider ORDER BY name",
            r => new ProviderRow(r.Int("id"), r.Text("name"), r.TextOrNull("notes")));
    }

    // ---- Facilities ----

    public int AddFacility(string name, DateOnly? activeFrom = null, DateOnly? activeTo = null, string? notes = null)
    {
        using var s = db.Open();
        return (int)s.Insert("INSERT INTO facility (name, active_from, active_to, notes) VALUES ($name, $from, $to, $notes)",
            ("$name", name), ("$from", activeFrom), ("$to", activeTo), ("$notes", notes));
    }

    public void UpdateFacility(FacilityRow f)
    {
        using var s = db.Open();
        RequireOne(s.Execute("UPDATE facility SET name = $name, active_from = $from, active_to = $to, notes = $notes WHERE id = $id",
            ("$id", f.Id), ("$name", f.Name), ("$from", f.ActiveFrom), ("$to", f.ActiveTo), ("$notes", f.Notes)), "facility", f.Id);
    }

    public void DeleteFacility(int id)
    {
        using var s = db.Open();
        RequireOne(s.Execute("DELETE FROM facility WHERE id = $id", ("$id", id)), "facility", id);
    }

    public List<FacilityRow> Facilities()
    {
        using var s = db.Open();
        return s.Query("SELECT id, name, active_from, active_to, notes FROM facility ORDER BY name",
            r => new FacilityRow(r.Int("id"), r.Text("name"), r.DateOrNull("active_from"), r.DateOrNull("active_to"), r.TextOrNull("notes")));
    }

    // ---- FTE periods ----

    /// <summary>Replaces all of a provider's FTE periods. Rejects overlapping periods.</summary>
    public void SetFtePeriods(int providerId, IEnumerable<FtePeriod> periods)
    {
        var list = periods.OrderBy(p => p.From).ToList();
        if (list.Any(p => p.ProviderId != providerId)) throw new ArgumentException("All periods must belong to the provider.");
        for (var i = 1; i < list.Count; i++)
            if (list[i - 1].To is null || list[i - 1].To >= list[i].From)
                throw new ArgumentException($"FTE periods overlap ({list[i - 1].From} and {list[i].From}).");

        using var s = db.Open();
        s.Begin();
        s.Execute("DELETE FROM fte_period WHERE provider_id = $p", ("$p", providerId));
        foreach (var p in list)
            s.Execute("INSERT INTO fte_period (provider_id, from_date, to_date, fte_percent) VALUES ($p, $from, $to, $fte)",
                ("$p", providerId), ("$from", p.From), ("$to", p.To), ("$fte", p.FtePercent));
        s.Commit();
    }

    public List<FtePeriod> FtePeriods(int? providerId = null)
    {
        using var s = db.Open();
        return s.Query(
            "SELECT provider_id, from_date, to_date, fte_percent FROM fte_period WHERE $p IS NULL OR provider_id = $p ORDER BY provider_id, from_date",
            r => new FtePeriod(r.Int("provider_id"), r.Date("from_date"), r.DateOrNull("to_date"), r.Int("fte_percent")),
            ("$p", providerId));
    }

    // ---- Holidays ----

    /// <summary>Adds or renames a holiday. The database rejects Saturdays and Sundays.</summary>
    public void SetHoliday(DateOnly date, string name)
    {
        using var s = db.Open();
        s.Execute("INSERT INTO holiday (date, name) VALUES ($d, $n) ON CONFLICT (date) DO UPDATE SET name = excluded.name",
            ("$d", date), ("$n", name));
    }

    public void DeleteHoliday(DateOnly date)
    {
        using var s = db.Open();
        s.Execute("DELETE FROM holiday WHERE date = $d", ("$d", date));
    }

    public List<HolidayRow> Holidays(DateOnly from, DateOnly to)
    {
        using var s = db.Open();
        return s.Query("SELECT date, name FROM holiday WHERE date BETWEEN $from AND $to ORDER BY date",
            r => new HolidayRow(r.Date("date"), r.Text("name")), ("$from", from), ("$to", to));
    }

    // ---- Facility closures ----

    public void SetClosure(int facilityId, DateOnly date, string? reason = null)
    {
        using var s = db.Open();
        s.Execute("""
            INSERT INTO facility_closure (facility_id, date, reason) VALUES ($f, $d, $r)
            ON CONFLICT (facility_id, date) DO UPDATE SET reason = excluded.reason
            """, ("$f", facilityId), ("$d", date), ("$r", reason));
    }

    public void DeleteClosure(int facilityId, DateOnly date)
    {
        using var s = db.Open();
        s.Execute("DELETE FROM facility_closure WHERE facility_id = $f AND date = $d", ("$f", facilityId), ("$d", date));
    }

    public List<ClosureRow> Closures(DateOnly from, DateOnly to)
    {
        using var s = db.Open();
        return s.Query("SELECT facility_id, date, reason FROM facility_closure WHERE date BETWEEN $from AND $to ORDER BY date, facility_id",
            r => new ClosureRow(r.Int("facility_id"), r.Date("date"), r.TextOrNull("reason")), ("$from", from), ("$to", to));
    }

    internal static void RequireOne(int rows, string what, object id)
    {
        if (rows == 0) throw new KeyNotFoundException($"No {what} with id {id}.");
    }
}
