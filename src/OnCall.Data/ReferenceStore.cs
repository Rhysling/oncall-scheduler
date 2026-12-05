using OnCall.Domain;

namespace OnCall.Data;

/// <param name="NoBalancing">A no-balancing provider (NBTP): see <see cref="Provider.NoBalancing"/>.</param>
public sealed record ProviderRow(int Id, string Name, string Code, string? Notes, bool NoBalancing = false);

public sealed record FacilityRow(int Id, string Name, string Code, DateOnly? ActiveFrom, DateOnly? ActiveTo, string? Notes)
{
    public bool IsActiveOn(DateOnly d) => (ActiveFrom is null || d >= ActiveFrom) && (ActiveTo is null || d <= ActiveTo);
}

public sealed record HolidayRow(DateOnly Date, string Name);

public sealed record ClosureRow(int FacilityId, DateOnly Date, string? Reason);

/// <summary>A name or code that another provider (or facility) already uses. The API answers 409.</summary>
public sealed class DuplicateValueException(string message) : Exception(message);

/// <summary>Providers, facilities, FTE periods, holidays and facility closures.</summary>
public sealed class ReferenceStore(Db db)
{
    // ---- Providers ----

    /// <summary>Adds a provider. The name is required; the code must satisfy <see cref="EntityCode"/>.</summary>
    public int AddProvider(string name, string code, string? notes = null, bool noBalancing = false)
    {
        (name, code) = (RequireName(name), EntityCode.Normalize(code));
        using var s = db.Open();
        s.Begin();
        RequireUnique(s, "provider", null, name, code);
        var id = (int)s.Insert("INSERT INTO provider (name, code, notes, no_balancing) VALUES ($name, $code, $notes, $nb)",
            ("$name", name), ("$code", code), ("$notes", notes), ("$nb", noBalancing));
        s.Commit();
        return id;
    }

    public void UpdateProvider(ProviderRow p)
    {
        var (name, code) = (RequireName(p.Name), EntityCode.Normalize(p.Code));
        using var s = db.Open();
        s.Begin();
        RequireUnique(s, "provider", p.Id, name, code);
        RequireOne(s.Execute("UPDATE provider SET name = $name, code = $code, notes = $notes, no_balancing = $nb WHERE id = $id",
            ("$id", p.Id), ("$name", name), ("$code", code), ("$notes", p.Notes), ("$nb", p.NoBalancing)), "provider", p.Id);
        s.Commit();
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
        return s.Query("SELECT id, name, code, notes, no_balancing FROM provider ORDER BY name",
            r => new ProviderRow(r.Int("id"), r.Text("name"), r.Text("code"), r.TextOrNull("notes"), r.Bool("no_balancing")));
    }

    // ---- Facilities ----

    /// <summary>Adds a facility. The name is required; the code must satisfy <see cref="EntityCode"/>.</summary>
    public int AddFacility(string name, string code, DateOnly? activeFrom = null, DateOnly? activeTo = null, string? notes = null)
    {
        (name, code) = (RequireName(name), EntityCode.Normalize(code));
        using var s = db.Open();
        s.Begin();
        RequireUnique(s, "facility", null, name, code);
        var id = (int)s.Insert("INSERT INTO facility (name, code, active_from, active_to, notes) VALUES ($name, $code, $from, $to, $notes)",
            ("$name", name), ("$code", code), ("$from", activeFrom), ("$to", activeTo), ("$notes", notes));
        s.Commit();
        return id;
    }

    public void UpdateFacility(FacilityRow f)
    {
        var (name, code) = (RequireName(f.Name), EntityCode.Normalize(f.Code));
        using var s = db.Open();
        s.Begin();
        RequireUnique(s, "facility", f.Id, name, code);
        RequireOne(s.Execute("""
            UPDATE facility SET name = $name, code = $code, active_from = $from, active_to = $to, notes = $notes
            WHERE id = $id
            """,
            ("$id", f.Id), ("$name", name), ("$code", code), ("$from", f.ActiveFrom), ("$to", f.ActiveTo), ("$notes", f.Notes)),
            "facility", f.Id);
        s.Commit();
    }

    public void DeleteFacility(int id)
    {
        using var s = db.Open();
        RequireOne(s.Execute("DELETE FROM facility WHERE id = $id", ("$id", id)), "facility", id);
    }

    public List<FacilityRow> Facilities()
    {
        using var s = db.Open();
        return s.Query("SELECT id, name, code, active_from, active_to, notes FROM facility ORDER BY name",
            r => new FacilityRow(r.Int("id"), r.Text("name"), r.Text("code"), r.DateOrNull("active_from"), r.DateOrNull("active_to"),
                r.TextOrNull("notes")));
    }

    private static string RequireName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("Name is required.") : name.Trim();

    /// <summary>Names and codes are unique per table, ignoring case (the columns are COLLATE NOCASE).</summary>
    private static void RequireUnique(DbSession s, string table, int? id, string name, string code)
    {
        var other = s.Query($"SELECT name, code FROM {table} WHERE (name = $name OR code = $code) AND id IS NOT $id",
            r => (Name: r.Text("name"), Code: r.Text("code")), ("$name", name), ("$code", code), ("$id", id)).FirstOrDefault();
        if (other.Name is null) return;
        throw new DuplicateValueException(string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase)
            ? $"Another {table} is already named \"{other.Name}\"."
            : $"Another {table} already uses the code \"{other.Code}\" ({other.Name}).");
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
