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

public sealed record ScheduleDetailDto(ScheduleRow Schedule, IReadOnlyList<SlotDto> Slots, EvaluationDto Evaluation);

public sealed record ConflictDto(string Summary, IReadOnlyList<ConflictItemDto> Items);

public sealed record ConflictItemDto(ConflictKind Kind, int? ProviderId, int? FacilityId, DateOnly? Date, int? RuleId, string Description);

public sealed record SolveOutcomeDto(
    int RunId, SolveStatus Status, int? ScheduleId, long? Objective, long? BestBound, long WallMs,
    IReadOnlyList<string> Errors, IReadOnlyList<ConflictDto> Conflicts, string StructuralNote);

/// <summary>Generating, re-solving and scoring schedules.</summary>
public sealed class ScheduleService(ProblemLoader loader, ScheduleStore schedules, SolverRunStore runs)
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
            scheduleId = schedules.CreateDraft(year, month, result.Assignments, name);
            if (source is not null) CarryOver(source, scheduleId.Value, result.Assignments);
            runs.AttachSchedule(runId, scheduleId.Value);
        }

        return new SolveOutcomeDto(runId, result.Status, scheduleId, result.ObjectiveValue, result.BestBound,
            (long)result.WallTime.TotalMilliseconds, result.Errors, conflicts, InfeasibilityExplainer.StructuralNote);
    }

    public ScheduleDetailDto Detail(int scheduleId)
    {
        var detail = schedules.Get(scheduleId) ?? throw new KeyNotFoundException($"No schedule with id {scheduleId}.");
        // With the pins: a pinned no-balancing provider's slot is allowed (a hand edit pins it).
        var problem = loader.Load(detail.Schedule.Year, detail.Schedule.Month)
            .WithPins(detail.Slots.Where(s => s.Pinned).Select(s => s.ToAssignment()).ToList());
        var evaluation = Evaluator.Evaluate(problem, detail.Assignments);
        var backups = BackupChecks.Check(problem, detail.Slots.Select(s => new BackupSlot(s.FacilityId, s.Date, s.ProviderId, s.BackupProviderId)).ToList());
        return new ScheduleDetailDto(
            detail.Schedule,
            detail.Slots.Select(s => new SlotDto(s.FacilityId, s.Date, s.ProviderId, s.BackupProviderId, s.Pinned)).ToList(),
            new EvaluationDto(evaluation.TotalCost, evaluation.IsFeasible, evaluation.CostByRule, evaluation.Costs, evaluation.Violations, backups));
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
