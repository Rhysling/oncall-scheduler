using OnCall.Domain;

namespace OnCall.Data;

public sealed record DatePreferenceRow(int ProviderId, DateOnly Date, int Value, string EnteredBy, string UpdatedAt);

public sealed record FacilityPreferenceRow(int ProviderId, int FacilityId, int Value, string EnteredBy, string UpdatedAt);

/// <summary>Provider × date and provider × facility preferences.</summary>
public sealed class PreferenceStore(Db db)
{
    /// <summary>Sets a date preference (−3 Forbidden … +3 Must). Storing 0 overrides any day-of-week rule for that date.</summary>
    public void SetDatePreference(int providerId, DateOnly date, int value, string enteredBy = "admin")
    {
        if (!DatePreference.IsValid(value)) throw new ArgumentOutOfRangeException(nameof(value));
        using var s = db.Open();
        s.Execute("""
            INSERT INTO date_preference (provider_id, date, value, entered_by, updated_at) VALUES ($p, $d, $v, $by, $at)
            ON CONFLICT (provider_id, date) DO UPDATE SET value = excluded.value, entered_by = excluded.entered_by, updated_at = excluded.updated_at
            """, ("$p", providerId), ("$d", date), ("$v", value), ("$by", enteredBy), ("$at", Dates.Now()));
    }

    /// <summary>Removes a date preference, so the date falls back to day-of-week rules or Neutral.</summary>
    public void ClearDatePreference(int providerId, DateOnly date)
    {
        using var s = db.Open();
        s.Execute("DELETE FROM date_preference WHERE provider_id = $p AND date = $d", ("$p", providerId), ("$d", date));
    }

    public List<DatePreferenceRow> DatePreferences(DateOnly from, DateOnly to, int? providerId = null)
    {
        using var s = db.Open();
        return s.Query("""
            SELECT provider_id, date, value, entered_by, updated_at FROM date_preference
            WHERE date BETWEEN $from AND $to AND ($p IS NULL OR provider_id = $p)
            ORDER BY date, provider_id
            """,
            r => new DatePreferenceRow(r.Int("provider_id"), r.Date("date"), r.Int("value"), r.Text("entered_by"), r.Text("updated_at")),
            ("$from", from), ("$to", to), ("$p", providerId));
    }

    /// <summary>Sets a facility preference (0 Cannot … 5 highest).</summary>
    public void SetFacilityPreference(int providerId, int facilityId, int value, string enteredBy = "admin")
    {
        if (!FacilityPreference.IsValid(value)) throw new ArgumentOutOfRangeException(nameof(value));
        using var s = db.Open();
        s.Execute("""
            INSERT INTO facility_preference (provider_id, facility_id, value, entered_by, updated_at) VALUES ($p, $f, $v, $by, $at)
            ON CONFLICT (provider_id, facility_id) DO UPDATE SET value = excluded.value, entered_by = excluded.entered_by, updated_at = excluded.updated_at
            """, ("$p", providerId), ("$f", facilityId), ("$v", value), ("$by", enteredBy), ("$at", Dates.Now()));
    }

    /// <summary>Removes a facility preference, so it falls back to the default (3).</summary>
    public void ClearFacilityPreference(int providerId, int facilityId)
    {
        using var s = db.Open();
        s.Execute("DELETE FROM facility_preference WHERE provider_id = $p AND facility_id = $f", ("$p", providerId), ("$f", facilityId));
    }

    public List<FacilityPreferenceRow> FacilityPreferences(int? providerId = null)
    {
        using var s = db.Open();
        return s.Query("""
            SELECT provider_id, facility_id, value, entered_by, updated_at FROM facility_preference
            WHERE $p IS NULL OR provider_id = $p ORDER BY provider_id, facility_id
            """,
            r => new FacilityPreferenceRow(r.Int("provider_id"), r.Int("facility_id"), r.Int("value"), r.Text("entered_by"), r.Text("updated_at")),
            ("$p", providerId));
    }
}
