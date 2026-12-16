using Google.OrTools.Sat;
using OnCall.Domain;
using OnCall.Domain.Scoring;

namespace OnCall.Solver;

public enum ConflictKind
{
    /// <summary>A facility needs a provider on a date.</summary>
    CoverageNeeded,
    /// <summary>A provider must work a date.</summary>
    Must,
    /// <summary>A provider is Forbidden on a date.</summary>
    Forbidden,
    /// <summary>A provider cannot cover a facility.</summary>
    CannotFacility,
    /// <summary>A provider is not active on a date (outside their FTE periods).</summary>
    Inactive,
    /// <summary>Hard keep-apart rule.</summary>
    KeepApart,
    /// <summary>Hard requires rule.</summary>
    Requires,
    /// <summary>Hard consecutive-days limit.</summary>
    ConsecutiveDays,
    /// <summary>Hard monthly day limit.</summary>
    MonthlyLimit,
    /// <summary>A pinned assignment in a draft being re-solved.</summary>
    Pinned,
    /// <summary>A no-balancing provider may only cover slots with an affirmative preference and no negative one.</summary>
    NoBalancing,
    /// <summary>A linked facility is covered with its host (by the host's provider, or a no-balancing provider alone).</summary>
    CoveredWith,
    /// <summary>
    /// A weekend-covered facility is covered on weekends with another (by that facility's provider, or its fallback's),
    /// unless a no-balancing provider covers it or the other's provider covers the facility linked to theirs.
    /// </summary>
    WeekendCoveredWith,
}

/// <summary>One administrator-entered hard rule taking part in a conflict.</summary>
public sealed record ConflictItem(ConflictKind Kind, int? ProviderId, int? FacilityId, DateOnly? Date, string Description)
{
    /// <summary>The ad hoc rule behind this item, if any (including day-of-week rules behind Must/Forbidden).</summary>
    public int? RuleId { get; init; }
}

/// <summary>A minimal set of hard rules that cannot all hold: dropping any one of them removes this conflict.</summary>
public sealed record Conflict(IReadOnlyList<ConflictItem> Items)
{
    public string Summary => Items.Count == 1
        ? $"This rule cannot be met: {Items[0].Description}"
        : $"These {Items.Count} rules cannot all be met:";
}

/// <summary>
/// Explains why no schedule exists. Builds a feasibility-only model where each administrator-entered hard rule
/// is switched on by its own assumption literal, asks CP-SAT for a set of assumptions that is infeasible,
/// shrinks it to a minimal set by deletion, then sets those rules aside and looks for further conflicts.
/// The two structural rules (one provider per facility-day, one facility per provider-day) always hold; a linked
/// facility covered together with its host counts as one facility while its own rule is switched on.
/// </summary>
public static class InfeasibilityExplainer
{
    public const string StructuralNote =
        "Each facility has at most one provider per day, and each provider covers at most one facility per day " +
        "(a facility and the one covered with it count as one, and so on weekends do a facility and the one it is covered with on weekends).";

    public static IReadOnlyList<Conflict> Explain(ScheduleProblem problem, int maxConflicts = 5, double timeLimitSeconds = 10)
    {
        var model = new CpModel();
        var days = problem.Days.ToList();
        var providers = problem.Providers.ToDictionary(p => p.Id, p => p.Name);
        var facilities = problem.Facilities.ToDictionary(f => f.Id, f => f.Name);

        // Every provider could be anywhere coverage is needed; the hard rules are added as switchable constraints.
        var x = new Dictionary<(int P, int F, DateOnly D), BoolVar>();
        foreach (var p in problem.Providers)
        foreach (var f in problem.Facilities)
        foreach (var d in days)
            if (problem.RequiresCoverage(f.Id, d))
                x[(p.Id, f.Id, d)] = model.NewBoolVar($"x_p{p.Id}_f{f.Id}_{d:yyyyMMdd}");

        List<BoolVar> ProviderDay(int p, DateOnly d) =>
            problem.Facilities.Where(f => x.ContainsKey((p, f.Id, d))).Select(f => x[(p, f.Id, d)]).ToList();

        var guards = new List<BoolVar>();
        var itemOf = new Dictionary<int, ConflictItem>();
        BoolVar Guard(ConflictItem item)
        {
            var g = model.NewBoolVar($"rule{guards.Count}");
            guards.Add(g);
            itemOf[g.GetIndex()] = item;
            return g;
        }

        // Structural rules: always on.
        foreach (var f in problem.Facilities)
        foreach (var d in days)
        {
            var vars = problem.Providers.Where(p => x.ContainsKey((p.Id, f.Id, d))).Select(p => (ILiteral)x[(p.Id, f.Id, d)]).ToList();
            if (vars.Count > 1) model.AddAtMostOne(vars);
        }
        // One facility per provider-day, and the linked-facility rules: one switch per linked facility.
        var linkGuards = new Dictionary<int, BoolVar>();
        BoolVar LinkGuard(int linkedId)
        {
            if (linkGuards.TryGetValue(linkedId, out var g)) return g;
            var host = problem.HostOf(linkedId)!.Value;
            return linkGuards[linkedId] = Guard(new(ConflictKind.CoveredWith, null, linkedId, null,
                $"{facilities[linkedId]} is covered with {facilities[host]}: by the provider covering {facilities[host]}, or by a no-balancing provider alone."));
        }
        var weekendGuards = new Dictionary<int, BoolVar>();
        BoolVar WeekendGuard(int facilityId)
        {
            if (weekendGuards.TryGetValue(facilityId, out var g)) return g;
            var with = facilities[problem.WeekendWithOf(facilityId)!.Value];
            var fallback = problem.WeekendFallbackOf(facilityId) is { } b ? $", or else by the provider covering {facilities[b]}" : "";
            return weekendGuards[facilityId] = Guard(new(ConflictKind.WeekendCoveredWith, null, facilityId, null,
                $"On weekends {facilities[facilityId]} is covered with {with}: by the provider covering {with} alone{fallback}, unless a no-balancing provider covers it or a provider who must work can cover only {facilities[facilityId]}."));
        }
        var dayLits = DayOfWork.Add(problem, model, x, LinkGuard, WeekendGuard);

        // Coverage needed.
        foreach (var f in problem.Facilities)
        foreach (var d in days)
        {
            if (!problem.RequiresCoverage(f.Id, d)) continue;
            var vars = problem.Providers.Select(p => x[(p.Id, f.Id, d)]).ToList();
            var g = Guard(new(ConflictKind.CoverageNeeded, null, f.Id, d, $"{facilities[f.Id]} needs a provider on {d:ddd MMM d}."));
            model.Add(LinearExpr.Sum(vars) >= 1).OnlyEnforceIf(g);
        }

        foreach (var p in problem.Providers)
        {
            // Cannot facility: one rule per provider × facility, as entered.
            foreach (var f in problem.Facilities)
            {
                if (problem.FacilityPreferenceOf(p.Id, f.Id) != FacilityPreference.Cannot) continue;
                var vars = days.Where(d => x.ContainsKey((p.Id, f.Id, d))).Select(d => x[(p.Id, f.Id, d)]).ToList();
                if (vars.Count == 0) continue;
                var g = Guard(new(ConflictKind.CannotFacility, p.Id, f.Id, null, $"{providers[p.Id]} cannot cover {facilities[f.Id]}."));
                model.Add(LinearExpr.Sum(vars) == 0).OnlyEnforceIf(g);
            }

            foreach (var d in days)
            {
                var vars = ProviderDay(p.Id, d);
                var pref = problem.DatePreferenceOf(p.Id, d);

                if (!problem.IsActive(p.Id, d) && vars.Count > 0)
                {
                    var g = Guard(new(ConflictKind.Inactive, p.Id, null, d, $"{providers[p.Id]} is not active on {d:ddd MMM d} (outside their FTE periods)."));
                    model.Add(LinearExpr.Sum(vars) == 0).OnlyEnforceIf(g);
                }
                var weekly = problem.WeeklyRuleFor(p.Id, d);
                var source = weekly is null ? "" : $" (weekly rule {weekly.Id})";
                if (pref == DatePreference.Forbidden && vars.Count > 0)
                {
                    var g = Guard(new(ConflictKind.Forbidden, p.Id, null, d, $"{providers[p.Id]} is Forbidden on {d:ddd MMM d}{source}.") { RuleId = weekly?.Id });
                    model.Add(LinearExpr.Sum(vars) == 0).OnlyEnforceIf(g);
                }
                if (pref == DatePreference.Must)
                {
                    var note = vars.Count == 0 ? " (no facility needs coverage that day)" : "";
                    var g = Guard(new(ConflictKind.Must, p.Id, null, d, $"{providers[p.Id]} must work {d:ddd MMM d}{source}{note}.") { RuleId = weekly?.Id });
                    model.Add(LinearExpr.Sum(vars) >= 1).OnlyEnforceIf(g);
                }
            }
        }

        // No-balancing providers: one switch each, for all the slots their rule doesn't allow.
        foreach (var p in problem.Providers.Where(p => p.NoBalancing))
        {
            var vars = x.Where(kv => kv.Key.P == p.Id && !problem.IsNoBalancingAllowed(p.Id, kv.Key.F, kv.Key.D)).Select(kv => kv.Value).ToList();
            if (vars.Count == 0) continue;
            var g = Guard(new(ConflictKind.NoBalancing, p.Id, null, null,
                $"{providers[p.Id]} is a no-balancing provider: only slots where they prefer the date or the facility and dislike neither, or pinned slots at a facility they don't dislike."));
            model.Add(LinearExpr.Sum(vars) == 0).OnlyEnforceIf(g);
        }

        // Pinned assignments: one switch each.
        foreach (var pin in problem.Pins)
        {
            if (!x.TryGetValue((pin.ProviderId, pin.FacilityId, pin.Date), out var v)) continue; // no coverage needed: nothing to pin
            var g = Guard(new(ConflictKind.Pinned, pin.ProviderId, pin.FacilityId, pin.Date,
                $"{providers[pin.ProviderId]} is pinned to {facilities[pin.FacilityId]} on {pin.Date:ddd MMM d}."));
            model.Add(v == 1).OnlyEnforceIf(g);
        }

        // Hard ad hoc rules: one switch per rule (per provider for consecutive-day rules that cover everyone).
        LinearExpr Working(int providerId, DateOnly d) => LinearExpr.Sum(dayLits[(providerId, d)]);
        var adHocGuards = new Dictionary<(int RuleId, int? ProviderId), BoolVar>();
        BoolVar AdHocGuard(AdHocCheck check, int? providerId, ConflictKind kind, string text)
        {
            var key = (check.Rule.Id, providerId);
            if (adHocGuards.TryGetValue(key, out var existing)) return existing;
            var note = check.Rule.Note is { } n ? $": {n}" : "";
            return adHocGuards[key] = Guard(new(kind, providerId, null, null, $"{text} (rule {check.Rule.Id}{note}).") { RuleId = check.Rule.Id });
        }
        foreach (var check in AdHocChecks.For(problem).Where(c => c.Strength == RuleStrength.Hard))
        {
            switch (check)
            {
                case BothWorkCheck c:
                {
                    var g = AdHocGuard(c, null, ConflictKind.KeepApart,
                        $"{providers[c.Apart.ProviderA]} and {providers[c.Apart.ProviderB]} must not be on call the same day");
                    model.Add(Working(c.Apart.ProviderA, c.Date) + Working(c.Apart.ProviderB, c.Date) <= 1).OnlyEnforceIf(g);
                    break;
                }
                case WorksWithoutCheck c:
                {
                    var g = AdHocGuard(c, c.Requires.ProviderId, ConflictKind.Requires,
                        $"{providers[c.Requires.ProviderId]} may only be on call when {providers[c.Requires.RequiredProviderId]} is");
                    model.Add(Working(c.Requires.ProviderId, c.Date) <= Working(c.Requires.RequiredProviderId, c.Date)).OnlyEnforceIf(g);
                    break;
                }
                case ConsecutiveCheck c:
                {
                    var g = AdHocGuard(c, c.ProviderId, ConflictKind.ConsecutiveDays,
                        $"{providers[c.ProviderId]} may work at most {c.Consecutive.MaxDays} days in a row");
                    model.Add(LinearExpr.Sum(c.CurrentDays.SelectMany(d => dayLits[(c.ProviderId, d)])) <= c.Consecutive.MaxDays - c.HistoryWorked)
                        .OnlyEnforceIf(g);
                    break;
                }
                case MonthlyCountCheck c:
                {
                    var range = $"{c.Limit.MinDays?.ToString() ?? "0"}–{c.Limit.MaxDays?.ToString() ?? "any"}";
                    var g = AdHocGuard(c, c.Limit.ProviderId, ConflictKind.MonthlyLimit,
                        $"{providers[c.Limit.ProviderId]} must have {range} days in {problem.FirstDay:MMM yyyy}");
                    var count = LinearExpr.Sum(days.SelectMany(d => dayLits[(c.Limit.ProviderId, d)]));
                    if (c.Limit.MaxDays is { } max) model.Add(count <= max).OnlyEnforceIf(g);
                    if (c.Limit.MinDays is { } min) model.Add(count >= min).OnlyEnforceIf(g);
                    break;
                }
            }
        }

        var byIndex = guards.ToDictionary(g => g.GetIndex());
        var active = guards.ToList();
        var conflicts = new List<Conflict>();
        while (conflicts.Count < maxConflicts)
        {
            var (status, core) = Solve(model, active, byIndex, timeLimitSeconds);
            if (status != CpSolverStatus.Infeasible || core.Count == 0) break;

            core = Minimize(model, core, byIndex, timeLimitSeconds);
            conflicts.Add(new Conflict(core
                .Select(g => itemOf[g.GetIndex()])
                .OrderBy(i => i.Date ?? DateOnly.MinValue).ThenBy(i => i.Kind).ThenBy(i => i.ProviderId)
                .ToList()));

            // Set this conflict's rules aside and look for another, independent one.
            var used = core.Select(g => g.GetIndex()).ToHashSet();
            active.RemoveAll(g => used.Contains(g.GetIndex()));
        }
        return conflicts;
    }

    /// <summary>Deletion-based shrinking: drop each rule in turn and keep the drop if still infeasible.</summary>
    private static List<BoolVar> Minimize(CpModel model, List<BoolVar> core, Dictionary<int, BoolVar> byIndex, double timeLimitSeconds)
    {
        var i = 0;
        while (i < core.Count)
        {
            var trial = core.Where((_, j) => j != i).ToList();
            var (status, sufficient) = Solve(model, trial, byIndex, timeLimitSeconds);
            if (status == CpSolverStatus.Infeasible)
            {
                // Keep the order (so rules before i stay checked) and take the solver's smaller set if it gave one.
                var keep = sufficient.Select(g => g.GetIndex()).ToHashSet();
                core = keep.Count > 0 ? trial.Where(g => keep.Contains(g.GetIndex())).ToList() : trial;
            }
            else
            {
                i++; // needed (or undecided within the time limit: keep it to be safe)
            }
        }
        return core;
    }

    private static (CpSolverStatus Status, List<BoolVar> Core) Solve(
        CpModel model, IReadOnlyCollection<BoolVar> assumptions, Dictionary<int, BoolVar> byIndex, double timeLimitSeconds)
    {
        model.ClearAssumptions();
        model.AddAssumptions(assumptions);
        // A single worker gives the most reliable infeasibility cores.
        var solver = new CpSolver { StringParameters = $"max_time_in_seconds:{timeLimitSeconds} num_workers:1" };
        var status = solver.Solve(model);
        if (status != CpSolverStatus.Infeasible) return (status, []);
        var core = solver.SufficientAssumptionsForInfeasibility()
            .Where(byIndex.ContainsKey)
            .Select(i => byIndex[i])
            .ToList();
        return (status, core);
    }
}
