using OnCall.Domain;

namespace OnCall.Data;

/// <summary>
/// The coverage of record: each month's published or history schedule. Imported history is a history schedule
/// (<see cref="ScheduleStore.ImportHistory"/>). The solver's history also takes a draft for a month with no schedule
/// of record (<see cref="CoverageForSolving"/>).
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

    /// <summary>
    /// The history a month is solved against, between two dates (inclusive): for each month, its schedule of record,
    /// or, if it has none, its latest draft (the most recently created; see <see cref="ScheduleStore.SolvingSources"/>).
    /// </summary>
    public List<Assignment> CoverageForSolving(DateOnly from, DateOnly to)
    {
        using var s = db.Open();
        return s.Query($"""
            SELECT facility_id, date, provider_id FROM schedule_assignment
            WHERE schedule_id IN ({ScheduleStore.SolvingSourceIdsSql}) AND date BETWEEN $from AND $to
            ORDER BY date, facility_id
            """,
            r => new Assignment(r.Int("facility_id"), r.Date("date"), r.Int("provider_id")), ("$from", from), ("$to", to));
    }
}
