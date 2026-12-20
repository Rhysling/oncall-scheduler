using System.Text.Json;
using OnCall.Data;
using OnCall.Domain;
using OnCall.Domain.Scoring;
using OnCall.Solver;

namespace OnCall.Api;

public sealed record SlotDto(int FacilityId, DateOnly Date, int ProviderId, int? BackupProviderId, bool Pinned);

public sealed record EvaluationDto(
    int TotalCost, bool IsFeasible, IReadOnlyDictionary<string, int> CostByRule,
    IReadOnlyList<CostItem> Costs, IReadOnlyList<Violation> Violations, IReadOnlyList<string> BackupWarnings);

/// <summary>A facility-day.</summary>
public sealed record FacilityDay(int FacilityId, DateOnly Date);

/// <summary>
/// A schedule with its slots. Drafts and published schedules are scored against the current rules (Evaluation);
/// a history schedule is not (Evaluation is null) and lists instead the facility-days that needed coverage but have
/// no provider (MissingDays, empty otherwise).
/// For a draft only (empty or null otherwise): EarlierDrafts are the drafts that stand in for earlier months with
/// no published or history schedule (each month's latest draft), as the history is now; ResolveReason, when set,
/// says why the draft must be re-solved before it can be published (the history it was solved against has changed).
/// SupersededById, for a draft in a month that now has a published or history schedule, is that schedule's id: the
/// draft is then read-only and can only be deleted.
/// </summary>
public sealed record ScheduleDetailDto(ScheduleRow Schedule, IReadOnlyList<SlotDto> Slots, EvaluationDto? Evaluation,
    IReadOnlyList<FacilityDay> MissingDays, IReadOnlyList<ScheduleRow> EarlierDrafts, string? ResolveReason, int? SupersededById = null);

public sealed record ConflictDto(string Summary, IReadOnlyList<ConflictItemDto> Items);

public sealed record ConflictItemDto(ConflictKind Kind, int? ProviderId, int? FacilityId, DateOnly? Date, int? RuleId, string Description);

public sealed record SolveOutcomeDto(
    int RunId, SolveStatus Status, int? ScheduleId, long? Objective, long? BestBound, long WallMs,
    IReadOnlyList<string> Errors, IReadOnlyList<ConflictDto> Conflicts, string StructuralNote);

/// <summary>Generating, re-solving and scoring schedules.</summary>
public sealed class ScheduleService(ProblemLoader loader, ScheduleStore schedules, SolverRunStore runs, SnapshotStore snapshots)
{
    public const double DefaultTimeLimitSeconds = 30;
    public const double MaxTimeLimitSeconds = 120;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // One solve at a time: CP-SAT already uses every core.
    private static readonly SemaphoreSlim SolveLock = new(1, 1);

    /// <summary>
    /// Solves a month and, if a schedule exists, saves it as a new draft. When <paramref name="fromScheduleId"/> is
    /// given, that schedule's pinned slots are kept, and backups carry over wherever the provider is unchanged.
    /// Every run is recorded with its inputs, whatever the outcome.
    /// </summary>
    public async Task<SolveOutcomeDto> Solve(int year, int month, double? timeLimitSeconds, int? fromScheduleId = null)
    {
        var limit = Math.Clamp(timeLimitSeconds ?? DefaultTimeLimitSeconds, 1, MaxTimeLimitSeconds);

        ScheduleDetail? source = null;
        if (fromScheduleId is { } sid)
        {
            source = schedules.Get(sid) ?? throw new KeyNotFoundException($"No schedule with id {sid}.");
            (year, month) = (source.Schedule.Year, source.Schedule.Month);
        }
        if (year is < 2000 or > 2100 || month is < 1 or > 12) throw new ArgumentException($"{year}-{month:00} is not a valid month.");
        if (schedules.GetOfRecord(year, month)?.Schedule is { } record)
            throw new InvalidOperationException(record.Status == ScheduleStatus.History
                ? $"{year}-{month:00} is recorded as history (schedule id {record.Id}); it can't get a new draft."
                : $"{year}-{month:00} already has a published schedule (id {record.Id}); it can't get a new draft or be re-solved. Edit that schedule instead.");
        if (schedules.EmptyMonthsBefore(year, month) is { Count: > 0 } empty)
            throw new InvalidOperationException(
                $"Every earlier month needs a schedule (at least a draft) before {year}-{month:00} can be generated; {string.Join(", ", empty)} {(empty.Count == 1 ? "has" : "have")} none.");

        var problem = loader.Load(year, month);
        if (source is not null)
            problem = problem.WithPins(source.Slots.Where(s => s.Pinned).Select(s => s.ToAssignment()).ToList());

        var options = new SolverOptions(TimeLimitSeconds: limit);
        var started = Dates.Now();
        SolveResult result;
        await SolveLock.WaitAsync();
        try { result = await Task.Run(() => CpSatScheduler.Solve(problem, options)); }
        finally { SolveLock.Release(); }

        var conflicts = result.Conflicts
            .Select(c => new ConflictDto(c.Summary, c.Items.Select(i => new ConflictItemDto(i.Kind, i.ProviderId, i.FacilityId, i.Date, i.RuleId, i.Description)).ToList()))
            .ToList();
        var runId = runs.Record(new SolverRunRow(0, year, month, started, (long)result.WallTime.TotalMilliseconds, result.Status.ToString(),
            result.ObjectiveValue, result.BestBound,
            JsonSerializer.Serialize(new { options.TimeLimitSeconds, options.Workers, ResolvedFrom = fromScheduleId }, Json),
            ProblemSnapshot.ToJson(problem),
            conflicts.Count > 0 ? JsonSerializer.Serialize(conflicts, Json) : null,
            null));

        int? scheduleId = null;
        if (result.Status is SolveStatus.Optimal or SolveStatus.Feasible)
        {
            var name = source is null ? $"Generated {DateTime.Now:yyyy-MM-dd HH:mm}" : $"Re-solve of #{source.Schedule.Id}";
            scheduleId = schedules.CreateDraft(year, month, result.Assignments, name, HistoryBasis.Of(problem));
            if (source is not null) CarryOver(source, scheduleId.Value, result.Assignments);
            runs.AttachSchedule(runId, scheduleId.Value);
        }

        return new SolveOutcomeDto(runId, result.Status, scheduleId, result.ObjectiveValue, result.BestBound,
            (long)result.WallTime.TotalMilliseconds, result.Errors, conflicts, InfeasibilityExplainer.StructuralNote);
    }

    public ScheduleDetailDto Detail(int scheduleId)
    {
        var detail = schedules.Get(scheduleId) ?? throw new KeyNotFoundException($"No schedule with id {scheduleId}.");
        var slots = detail.Slots.Select(s => new SlotDto(s.FacilityId, s.Date, s.ProviderId, s.BackupProviderId, s.Pinned)).ToList();
        var (year, month) = (detail.Schedule.Year, detail.Schedule.Month);
        if (detail.Schedule.Status == ScheduleStatus.History)
            return new ScheduleDetailDto(detail.Schedule, slots, null, MissingDays(year, month, detail.Assignments), [], null);

        // With the pins: a pinned no-balancing provider's slot is allowed (a hand edit pins it).
        var problem = loader.Load(year, month)
            .WithPins(detail.Slots.Where(s => s.Pinned).Select(s => s.ToAssignment()).ToList());
        var evaluation = Evaluator.Evaluate(problem, detail.Assignments);
        var backups = BackupChecks.Check(problem, detail.Slots.Select(s => new BackupSlot(s.FacilityId, s.Date, s.ProviderId, s.BackupProviderId)).ToList());
        var isDraft = detail.Schedule.Status == ScheduleStatus.Draft;
        return new ScheduleDetailDto(detail.Schedule, slots,
            new EvaluationDto(evaluation.TotalCost, evaluation.IsFeasible, evaluation.CostByRule, evaluation.Costs, evaluation.Violations, backups),
            [],
            isDraft ? schedules.DraftsUsedBefore(year, month) : [],
            isDraft ? ResolveReason(schedules.HistoryBasisOf(scheduleId), HistoryBasis.Of(problem)) : null,
            schedules.SupersededBy(scheduleId));
    }

    /// <summary>
    /// Publishes a draft, provided it was solved against the history as it is now (see
    /// <see cref="ScheduleStore.Publish"/>). First saves a snapshot of oncall.db, "Before publishing January 2027",
    /// which is deleted again if the publish is refused.
    /// </summary>
    public ScheduleDetailDto Publish(int scheduleId)
    {
        var schedule = schedules.Get(scheduleId)?.Schedule ?? throw new KeyNotFoundException($"No schedule with id {scheduleId}.");
        var basis = HistoryBasis.Of(loader.Load(schedule.Year, schedule.Month));
        var snapshotId = snapshots.Take($"Before publishing {MonthName(schedule.Year, schedule.Month)}");
        try
        {
            schedules.Publish(scheduleId, basis);
        }
        catch
        {
            snapshots.Delete(snapshotId);
            throw;
        }
        return Detail(scheduleId);
    }

    private static string MonthName(int year, int month) =>
        $"{System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month)} {year}";

    private static string? ResolveReason(string? solvedAgainst, string current) =>
        solvedAgainst is null ? "This draft doesn't record the history it was solved against (it was made before that was kept). Re-solve it before publishing."
        : solvedAgainst != current ? "Earlier months' schedules have changed since this draft was solved (a draft it used was edited or replaced, or a published or history month was edited), so it's out of date. Re-solve it before publishing."
        : null;

    /// <summary>
    /// Facility-days of a month that needed coverage (facility open, not closed that day) but have no provider in
    /// <paramref name="assignments"/>. Only the facility calendar is used, none of the rules.
    /// </summary>
    public List<FacilityDay> MissingDays(int year, int month, IEnumerable<Assignment> assignments)
    {
        var problem = loader.Load(year, month);
        var covered = assignments.Select(a => (a.FacilityId, a.Date)).ToHashSet();
        return problem.Days
            .SelectMany(d => problem.Facilities.Select(f => (f.Id, d)))
            .Where(x => problem.RequiresCoverage(x.Id, x.d) && !covered.Contains(x))
            .Select(x => new FacilityDay(x.Id, x.d))
            .ToList();
    }

    /// <summary>Keeps pins, and backups wherever the new draft has the same provider in that slot.</summary>
    private void CarryOver(ScheduleDetail source, int newScheduleId, IReadOnlyList<Assignment> assignments)
    {
        var assigned = assignments.ToDictionary(a => (a.FacilityId, a.Date), a => a.ProviderId);
        foreach (var slot in source.Slots)
        {
            if (!assigned.TryGetValue((slot.FacilityId, slot.Date), out var provider) || provider != slot.ProviderId) continue;
            if (slot.Pinned) schedules.SetPinned(newScheduleId, slot.FacilityId, slot.Date, true);
            if (slot.BackupProviderId is { } backup) schedules.SetBackup(newScheduleId, slot.FacilityId, slot.Date, backup);
        }
    }
}
