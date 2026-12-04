namespace OnCall.Data;

/// <summary>
/// One solver run. The JSON fields are produced by the caller (options, a <see cref="ProblemSnapshot"/> of the
/// inputs, and any conflicts), so this project does not depend on the solver.
/// </summary>
public sealed record SolverRunRow(
    int Id, int Year, int Month, string StartedAt, long WallMs, string Status, long? Objective, long? BestBound,
    string OptionsJson, string InputSnapshotJson, string? ConflictsJson, int? ScheduleId);

public sealed class SolverRunStore(Db db)
{
    public int Record(SolverRunRow run)
    {
        using var s = db.Open();
        return (int)s.Insert("""
            INSERT INTO solver_run (year, month, started_at, wall_ms, status, objective, best_bound, options, input_snapshot, conflicts, schedule_id)
            VALUES ($y, $m, $start, $ms, $status, $obj, $bound, $opts, $input, $conflicts, $sched)
            """, ("$y", run.Year), ("$m", run.Month), ("$start", run.StartedAt), ("$ms", run.WallMs), ("$status", run.Status),
            ("$obj", run.Objective), ("$bound", run.BestBound), ("$opts", run.OptionsJson), ("$input", run.InputSnapshotJson),
            ("$conflicts", run.ConflictsJson), ("$sched", run.ScheduleId));
    }

    public void AttachSchedule(int runId, int scheduleId)
    {
        using var s = db.Open();
        ReferenceStore.RequireOne(s.Execute("UPDATE solver_run SET schedule_id = $s WHERE id = $id", ("$id", runId), ("$s", scheduleId)), "solver run", runId);
    }

    public SolverRunRow? Get(int id)
    {
        using var s = db.Open();
        return s.Query(Select + " WHERE id = $id", Map, ("$id", id)).SingleOrDefault();
    }

    /// <summary>Runs for a month, newest first (without the large input snapshots).</summary>
    public List<SolverRunRow> List(int year, int month)
    {
        using var s = db.Open();
        return s.Query(Select.Replace("input_snapshot", "'{}' AS input_snapshot") + " WHERE year = $y AND month = $m ORDER BY id DESC",
            Map, ("$y", year), ("$m", month));
    }

    private const string Select =
        "SELECT id, year, month, started_at, wall_ms, status, objective, best_bound, options, input_snapshot, conflicts, schedule_id FROM solver_run";

    private static SolverRunRow Map(Microsoft.Data.Sqlite.SqliteDataReader r) => new(
        r.Int("id"), r.Int("year"), r.Int("month"), r.Text("started_at"), r.GetInt64(r.GetOrdinal("wall_ms")), r.Text("status"),
        r.LongOrNull("objective"), r.LongOrNull("best_bound"), r.Text("options"), r.Text("input_snapshot"),
        r.TextOrNull("conflicts"), r.IntOrNull("schedule_id"));
}
