using OnCall.Domain;

namespace OnCall.Data;

/// <summary>
/// The coverage of record, used as history: each month's published or history schedule. Imported history is a
/// history schedule (<see cref="ScheduleStore.ImportHistory"/>).
/// </summary>
public sealed class CoverageStore(Db db)
{
    /// <summary>Coverage of record between two dates (inclusive).</summary>
    public List<Assignment> CoverageOfRecord(DateOnly from, DateOnly to)
    {
        using var s = db.Open();
        return s.Query("""
            SELECT facility_id, date, provider_id FROM coverage_of_record
            WHERE date BETWEEN $from AND $to ORDER BY date, facility_id
            """,
            r => new Assignment(r.Int("facility_id"), r.Date("date"), r.Int("provider_id")), ("$from", from), ("$to", to));
    }
}
