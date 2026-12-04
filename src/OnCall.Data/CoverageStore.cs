using OnCall.Domain;

namespace OnCall.Data;

public enum CoverageSource { Manual, Import }

public sealed record ActualCoverageRow(int FacilityId, DateOnly Date, int ProviderId, CoverageSource Source, string? Note, string RecordedAt);

/// <summary>
/// Actual coverage (who really covered a facility-day) and the coverage of record used as history:
/// actual where recorded, otherwise the published schedule.
/// </summary>
public sealed class CoverageStore(Db db)
{
    public void RecordActual(int facilityId, DateOnly date, int providerId, string? note = null) =>
        Upsert([new Assignment(facilityId, date, providerId)], CoverageSource.Manual, note);

    public void RemoveActual(int facilityId, DateOnly date)
    {
        using var s = db.Open();
        s.Execute("DELETE FROM actual_coverage WHERE facility_id = $f AND date = $d", ("$f", facilityId), ("$d", date));
    }

    /// <summary>Bulk import (e.g. pre-go-live history) in one transaction. Existing rows for the same facility-day are replaced.</summary>
    public int Import(IEnumerable<Assignment> coverage, string? note = null) => Upsert(coverage, CoverageSource.Import, note);

    public List<ActualCoverageRow> Actuals(DateOnly from, DateOnly to)
    {
        using var s = db.Open();
        return s.Query("""
            SELECT facility_id, date, provider_id, source, note, recorded_at FROM actual_coverage
            WHERE date BETWEEN $from AND $to ORDER BY date, facility_id
            """,
            r => new ActualCoverageRow(r.Int("facility_id"), r.Date("date"), r.Int("provider_id"),
                Enum.Parse<CoverageSource>(r.Text("source"), ignoreCase: true), r.TextOrNull("note"), r.Text("recorded_at")),
            ("$from", from), ("$to", to));
    }

    /// <summary>Coverage of record between two dates (inclusive): actual where recorded, otherwise published.</summary>
    public List<Assignment> CoverageOfRecord(DateOnly from, DateOnly to)
    {
        using var s = db.Open();
        return s.Query("""
            SELECT facility_id, date, provider_id FROM coverage_of_record
            WHERE date BETWEEN $from AND $to ORDER BY date, facility_id
            """,
            r => new Assignment(r.Int("facility_id"), r.Date("date"), r.Int("provider_id")), ("$from", from), ("$to", to));
    }

    private int Upsert(IEnumerable<Assignment> coverage, CoverageSource source, string? note)
    {
        using var s = db.Open();
        s.Begin();
        using var cmd = s.Command("""
            INSERT INTO actual_coverage (facility_id, date, provider_id, source, note, recorded_at) VALUES ($f, $d, $p, $src, $note, $at)
            ON CONFLICT (facility_id, date) DO UPDATE SET provider_id = excluded.provider_id, source = excluded.source,
                note = excluded.note, recorded_at = excluded.recorded_at
            """, ("$f", 0), ("$d", ""), ("$p", 0), ("$src", source.ToString().ToLowerInvariant()), ("$note", note), ("$at", Dates.Now()));
        var count = 0;
        foreach (var a in coverage)
        {
            cmd.Parameters["$f"].Value = a.FacilityId;
            cmd.Parameters["$d"].Value = Dates.Format(a.Date);
            cmd.Parameters["$p"].Value = a.ProviderId;
            count += cmd.ExecuteNonQuery();
        }
        s.Commit();
        return count;
    }
}
