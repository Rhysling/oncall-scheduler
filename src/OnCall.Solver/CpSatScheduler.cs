using System.Diagnostics;
using Google.OrTools.Sat;
using OnCall.Domain;
using OnCall.Domain.Scoring;

namespace OnCall.Solver;

public sealed record SolverOptions(double TimeLimitSeconds = 30, int Workers = 8, bool ExplainInfeasibility = true);

public enum SolveStatus
{
    /// <summary>Best possible schedule under the current rules.</summary>
    Optimal,
    /// <summary>A valid schedule, but the time limit ran out before it was proven best.</summary>
    Feasible,
    /// <summary>The hard rules cannot all be satisfied.</summary>
    Infeasible,
    /// <summary>Time ran out before any valid schedule was found.</summary>
    Unknown,
    /// <summary>The input or the model was malformed.</summary>
    Invalid,
}

public sealed record SolveResult(
    SolveStatus Status,
    IReadOnlyList<Assignment> Assignments,
    long? ObjectiveValue,
    long? BestBound,
    TimeSpan WallTime,
    IReadOnlyList<string> Errors)
{
    /// <summary>When <see cref="Status"/> is Infeasible: minimal sets of hard rules that cannot all hold.</summary>
    public IReadOnlyList<Conflict> Conflicts { get; init; } = [];
}

/// <summary>
/// Builds a CP-SAT model for one month from a <see cref="ScheduleProblem"/> and solves it.
///
/// With no-balancing providers (NBTPs) the solve has two stages. Stage 1 places the NBTPs: it fills as many of
/// their affirmative slots as it can (stronger preferences first) while every hard rule for everyone still holds.
/// Stage 2 fixes those slots and optimizes the rest with the usual objective, which then equals the Evaluator.
/// Without NBTPs only stage 2 runs.
/// </summary>
public static partial class CpSatScheduler
{
    private sealed record Built(
        CpModel Model,
        Dictionary<(int P, int F, DateOnly D), BoolVar> X,
        ILookup<(int P, DateOnly D), BoolVar> DayLits,
        LinearExprBuilder Objective);

    public static SolveResult Solve(ScheduleProblem problem, SolverOptions? options = null)
    {
        options ??= new SolverOptions();
        var errors = problem.Validate();
        if (errors.Count > 0)
            return new SolveResult(SolveStatus.Invalid, [], null, null, TimeSpan.Zero, errors);

        var sw = Stopwatch.StartNew();
        IReadOnlyList<Assignment>? placed = null;
        var placedProvenBest = true;
        if (problem.Providers.Any(p => p.NoBalancing))
        {
            var stage1 = PlaceNoBalancingProviders(problem, options.TimeLimitSeconds, options.Workers);
            if (stage1.Status is not (CpSolverStatus.Optimal or CpSolverStatus.Feasible))
                return Failed(problem, options, Map(stage1.Status), sw, stage1.Error);
            placed = stage1.Placed;
            placedProvenBest = stage1.Status == CpSolverStatus.Optimal;
        }

        var built = Build(problem, placed ?? [], scored: true);
        var model = built.Model;
        if (placed is not null)
        {
            var keep = placed.Select(a => (a.ProviderId, a.FacilityId, a.Date)).ToHashSet();
            foreach (var ((p, f, d), v) in built.X)
                if (problem.IsNoBalancing(p)) model.Add(v == (keep.Contains((p, f, d)) ? 1 : 0));
        }
        model.Minimize(built.Objective);

        var remaining = Math.Max(1, options.TimeLimitSeconds - sw.Elapsed.TotalSeconds);
        var solver = new CpSolver
        {
            StringParameters = $"max_time_in_seconds:{remaining} num_workers:{options.Workers}",
        };
        var status = Map(solver.Solve(model));
        if (status == SolveStatus.Optimal && !placedProvenBest) status = SolveStatus.Feasible; // stage 1 ran out of time
        if (status is not (SolveStatus.Optimal or SolveStatus.Feasible))
            return Failed(problem, options, status, sw, status == SolveStatus.Invalid ? model.Validate() : null);
        sw.Stop();

        var assignments = built.X.Where(kv => solver.BooleanValue(kv.Value))
            .Select(kv => new Assignment(kv.Key.F, kv.Key.D, kv.Key.P))
            .OrderBy(a => a.Date).ThenBy(a => a.FacilityId)
            .ToList();

        return new SolveResult(status, assignments,
            (long)Math.Round(solver.ObjectiveValue), (long)Math.Round(solver.BestObjectiveBound), sw.Elapsed, []);
    }

    private static SolveStatus Map(CpSolverStatus status) => status switch
    {
        CpSolverStatus.Optimal => SolveStatus.Optimal,
        CpSolverStatus.Feasible => SolveStatus.Feasible,
        CpSolverStatus.Infeasible => SolveStatus.Infeasible,
        CpSolverStatus.ModelInvalid => SolveStatus.Invalid,
        _ => SolveStatus.Unknown,
    };

    private static SolveResult Failed(ScheduleProblem problem, SolverOptions options, SolveStatus status, Stopwatch sw, string? error)
    {
        if (status == SolveStatus.Infeasible && options.ExplainInfeasibility)
        {
            var conflicts = InfeasibilityExplainer.Explain(problem); // included in the wall time
            return new SolveResult(status, [], null, null, sw.Elapsed, []) { Conflicts = conflicts };
        }
        return new SolveResult(status, [], null, null, sw.Elapsed, error is null ? [] : [error]);
    }

    /// <summary>
    /// Stage 1: the hard model only, maximizing the no-balancing providers' slots. Each slot is worth a large
    /// constant plus its <see cref="ScheduleProblem.AffirmativeStrength"/>, the constant being larger than all
    /// strengths together: the most slots first, then the strongest preferences among equally many.
    /// </summary>
    private static (CpSolverStatus Status, IReadOnlyList<Assignment> Placed, string? Error) PlaceNoBalancingProviders(
        ScheduleProblem problem, double timeLimitSeconds, int workers)
    {
        var built = Build(problem, [], scored: false);
        var slots = built.X.Where(kv => problem.IsNoBalancing(kv.Key.P)).ToList();
        var maxStrength = 2 * DatePreference.PreferStrongly + FacilityPreference.Highest; // comfortably above any one slot
        long slotWeight = (long)maxStrength * slots.Count + 1;
        var objective = LinearExpr.NewBuilder();
        foreach (var ((p, f, d), v) in slots)
            objective.AddTerm(v, slotWeight + problem.AffirmativeStrength(p, f, d));
        built.Model.Maximize(objective);

        var solver = new CpSolver { StringParameters = $"max_time_in_seconds:{timeLimitSeconds} num_workers:{workers}" };
        var status = solver.Solve(built.Model);
        if (status is not (CpSolverStatus.Optimal or CpSolverStatus.Feasible))
            return (status, [], status == CpSolverStatus.ModelInvalid ? built.Model.Validate() : null);
        var placed = slots.Where(kv => solver.BooleanValue(kv.Value))
            .Select(kv => new Assignment(kv.Key.F, kv.Key.D, kv.Key.P))
            .ToList();
        return (status, placed, null);
    }

    /// <summary>
    /// The model: assignment variables and every hard rule. When <paramref name="scored"/>, also the objective (the
    /// same per-term costs the Evaluator uses); <paramref name="placed"/> are the no-balancing providers' slots,
    /// which balancing takes out of the total to share.
    /// </summary>
    private static Built Build(ScheduleProblem problem, IReadOnlyList<Assignment> placed, bool scored)
    {
        var model = new CpModel();
        var days = problem.Days.ToList();

        // x[p,f,d] exists only where the assignment is allowed: coverage needed, not Forbidden, not Cannot, and for
        // a no-balancing provider an affirmative or pinned slot.
        var x = new Dictionary<(int P, int F, DateOnly D), BoolVar>();
        foreach (var p in problem.Providers)
        foreach (var f in problem.Facilities)
        foreach (var d in days)
            if (problem.RequiresCoverage(f.Id, d) && problem.IsEligible(p.Id, f.Id, d))
                x[(p.Id, f.Id, d)] = model.NewBoolVar($"x_p{p.Id}_f{f.Id}_{d:yyyyMMdd}");

        var byFacilityDay = x.ToLookup(kv => (kv.Key.F, kv.Key.D), kv => (ILiteral)kv.Value);

        // Hard: each facility-day needing coverage has exactly one provider.
        foreach (var f in problem.Facilities)
        foreach (var d in days)
            if (problem.RequiresCoverage(f.Id, d))
                model.AddExactlyOne(byFacilityDay[(f.Id, d)]); // empty → infeasible, as it should be

        // Hard: a provider covers one facility per day, or a host and its linked facility together, and the
        // linked-facility rules. dayLits[p, d]: at most one true, and one true exactly when p works on d, so every
        // day-based rule below counts a day once.
        var dayLits = DayOfWork.Add(problem, model, x);

        // Hard: a provider works on Must dates.
        foreach (var p in problem.Providers)
        foreach (var d in days)
            if (problem.DatePreferenceOf(p.Id, d) == DatePreference.Must)
                model.AddExactlyOne(dayLits[(p.Id, d)]); // empty → infeasible, as it should be

        // Hard: pinned assignments stay. A pin that breaks another hard rule has no variable → infeasible
        // (the explainer then names the pin and the rule it collides with).
        foreach (var pin in problem.Pins)
        {
            if (x.TryGetValue((pin.ProviderId, pin.FacilityId, pin.Date), out var v)) model.Add(v == 1);
            else model.AddBoolOr([]);
        }

        var objective = LinearExpr.NewBuilder();
        if (!scored)
        {
            // Hard ad hoc rules only; soft terms go to an objective nobody reads.
            AddAdHocRules(problem, model, dayLits, objective);
            return new Built(model, x, dayLits, objective);
        }

        // Objective: the same per-term costs the Evaluator uses (CostModel).
        foreach (var ((p, f, _), v) in x)
        {
            var cost = CostModel.FacilityPreferenceCost(problem, p, f);
            if (cost != 0) objective.AddTerm(v, cost);
        }
        foreach (var p in problem.Providers)
        foreach (var d in days)
        {
            // Avoided date: once per day worked. Missed preferred date costs c when the provider is not working that
            // day: c · (1 − Σ dayLits[p,d]).
            var avoided = CostModel.AvoidedDateCost(problem, p.Id, d);
            if (avoided != 0)
                foreach (var v in dayLits[(p.Id, d)]) objective.AddTerm(v, avoided);
            var c = CostModel.MissedPreferredDateCost(problem, p.Id, d);
            if (c == 0) continue;
            objective.Add(c);
            foreach (var v in dayLits[(p.Id, d)]) objective.AddTerm(v, -c);
        }

        // Balancing: dev_p = |Scale·(history_p + Σ matching x) − target_p| exactly (not just ≥), so the objective
        // equals the Evaluator's score for any solution, including non-optimal ones at a time limit.
        foreach (var rule in Balancing.ActiveRules(problem))
        {
            var targets = Balancing.Targets(problem, rule, placed);
            if (targets.Count == 0) continue;
            var matchingDays = days.Where(d => Balancing.Matches(problem, rule.Filter, d)).ToList();
            var deviations = new List<IntVar>(); // of providers active this month: the largest is counted again
            long maxUpper = 0;
            foreach (var t in targets)
            {
                var count = LinearExpr.NewBuilder();
                foreach (var d in matchingDays)
                foreach (var v in dayLits[(t.ProviderId, d)]) // a linked facility's day counts through its host
                    count.AddTerm(v, Balancing.Scale);
                count.Add(Balancing.Scale * t.HistoryCount - t.TargetTenths);

                var upper = Balancing.Scale * (t.HistoryCount + matchingDays.Count) + t.TargetTenths;
                var dev = model.NewIntVar(0, upper, $"dev_{rule.Name}_p{t.ProviderId}");
                model.AddAbsEquality(dev, count);
                objective.AddTerm(dev, rule.Weight);
                if (!Balancing.CountsForLargest(problem, t.ProviderId)) continue;
                maxUpper = Math.Max(maxUpper, upper);
                deviations.Add(dev);
            }
            if (deviations.Count == 0) continue;
            var worst = model.NewIntVar(0, maxUpper, $"maxdev_{rule.Name}");
            model.AddMaxEquality(worst, deviations);
            objective.AddTerm(worst, rule.Weight);
        }

        AddWeekendRules(problem, model, x, dayLits, objective, placed);
        AddAdHocRules(problem, model, dayLits, objective);
        return new Built(model, x, dayLits, objective);
    }

    /// <summary>
    /// Weekend handoffs and back-to-back weekends. Every AND/OR is modeled exactly (not just bounded), so the
    /// objective equals the Evaluator's score for any solution. History days enter as constants.
    /// No-balancing providers are exempt from both: a handoff to or from one costs nothing, and they have no
    /// back-to-back cost. Their slots this month are <paramref name="placed"/> (fixed by stage 1).
    /// </summary>
    private static void AddWeekendRules(ScheduleProblem problem, CpModel model,
        Dictionary<(int P, int F, DateOnly D), BoolVar> x, ILookup<(int P, DateOnly D), BoolVar> dayLits,
        LinearExprBuilder objective, IReadOnlyList<Assignment> placed)
    {
        var placedSlots = placed.Select(a => (a.FacilityId, a.Date)).ToHashSet();
        bool CoveredByNoBalancing(int facilityId, DateOnly d) => problem.IsInMonth(d)
            ? placedSlots.Contains((facilityId, d))
            : problem.HistoryProviderAt(facilityId, d) is { } p && problem.IsNoBalancing(p);

        BoolVar And(ILiteral a, ILiteral b, string name)
        {
            var y = model.NewBoolVar(name);
            model.AddImplication(y, a);
            model.AddImplication(y, b);
            model.AddBoolOr([y, a.Not(), b.Not()]);
            return y;
        }

        // Handoff cost w unless the same provider covers both days: w · (1 − Σ_p same_p).
        var handoffWeight = problem.Weights.WeekendHandoff;
        if (handoffWeight > 0)
        {
            foreach (var pair in WeekendRules.HandoffPairs(problem))
            {
                if (CoveredByNoBalancing(pair.FacilityId, pair.From) || CoveredByNoBalancing(pair.FacilityId, pair.To)) continue;
                objective.Add(handoffWeight);
                if (problem.IsInMonth(pair.From))
                {
                    foreach (var p in problem.Providers)
                        if (x.TryGetValue((p.Id, pair.FacilityId, pair.From), out var a)
                            && x.TryGetValue((p.Id, pair.FacilityId, pair.To), out var b))
                            objective.AddTerm(And(a, b, $"same_p{p.Id}_f{pair.FacilityId}_{pair.From:yyyyMMdd}"), -handoffWeight);
                }
                else if (problem.HistoryProviderAt(pair.FacilityId, pair.From) is { } previous
                         && x.TryGetValue((previous, pair.FacilityId, pair.To), out var continues))
                {
                    objective.AddTerm(continues, -handoffWeight);
                }
            }
        }

        // Split weekend: w · Σ_p (covers(p, Fri) ∧ ¬covers(p, Sat) ∧ covers(p, Sun)).
        var splitWeight = problem.Weights.SplitWeekend;
        if (splitWeight > 0)
        {
            // covers(p, f, d): a constant for a history day or a provider with no variable, else the variable.
            (bool Constant, ILiteral? Literal) Covers(int providerId, int facilityId, DateOnly d) =>
                !problem.IsInMonth(d) ? (problem.HistoryProviderAt(facilityId, d) == providerId, null)
                : x.TryGetValue((providerId, facilityId, d), out var v) ? (false, v)
                : (false, null);

            foreach (var t in WeekendRules.SplitTriples(problem))
            {
                if (t.Weekend.Days.Any(d => CoveredByNoBalancing(t.FacilityId, d))) continue;
                foreach (var p in problem.Providers)
                {
                    var (fri, sat, sun) = (Covers(p.Id, t.FacilityId, t.Weekend.Friday),
                        Covers(p.Id, t.FacilityId, t.Weekend.Saturday), Covers(p.Id, t.FacilityId, t.Weekend.Sunday));
                    // Each condition is true, false, or a literal; the term is their exact AND.
                    var conditions = new List<ILiteral>();
                    var impossible = false;
                    void Need((bool Constant, ILiteral? Literal) c, bool negate)
                    {
                        if (c.Literal is { } lit) conditions.Add(negate ? lit.Not() : lit);
                        else if (c.Constant == negate) impossible = true;
                    }
                    Need(fri, false);
                    Need(sat, true);
                    Need(sun, false);
                    if (impossible) continue;
                    if (conditions.Count == 0) { objective.Add(splitWeight); continue; }
                    if (conditions.Count == 1) { objective.AddTerm(conditions[0], splitWeight); continue; }
                    var y = model.NewBoolVar($"split_p{p.Id}_f{t.FacilityId}_{t.Weekend.Friday:yyyyMMdd}");
                    foreach (var c in conditions) model.AddImplication(y, c);
                    model.AddBoolOr([y, .. conditions.Select(c => c.Not())]);
                    objective.AddTerm(y, splitWeight);
                }
            }
        }

        // Back-to-back: w · (worked(p, w1) ∧ worked(p, w2)).
        var backToBackWeight = problem.Weights.BackToBackWeekends;
        if (backToBackWeight > 0)
        {
            // worked(p, w): Always (worked it in history), Never (no history, no possible assignment),
            // or an exact OR over this month's assignment variables.
            var worked = new Dictionary<(int, DateOnly), (bool Always, BoolVar? Literal)>();
            (bool Always, BoolVar? Literal) Worked(int providerId, Weekend w)
            {
                if (worked.TryGetValue((providerId, w.Friday), out var cached)) return cached;
                (bool, BoolVar?) result;
                if (WeekendRules.WorkedInHistory(problem, providerId, w))
                    result = (true, null);
                else
                {
                    var vars = WeekendRules.CurrentDays(problem, w).SelectMany(d => dayLits[(providerId, d)]).ToList();
                    if (vars.Count == 0) result = (false, null);
                    else if (vars.Count == 1) result = (false, vars[0]);
                    else
                    {
                        var any = model.NewBoolVar($"wkd_p{providerId}_{w.Friday:yyyyMMdd}");
                        model.AddMaxEquality(any, vars);
                        result = (false, any);
                    }
                }
                worked[(providerId, w.Friday)] = result;
                return result;
            }

            foreach (var pair in WeekendRules.BackToBackPairs(problem))
            foreach (var p in problem.BalancedProviders)
            {
                var (a, b) = (Worked(p.Id, pair.First), Worked(p.Id, pair.Second));
                if (a.Always && b.Always) objective.Add(backToBackWeight);
                else if (a.Always && b.Literal is { } bOnly) objective.AddTerm(bOnly, backToBackWeight);
                else if (b.Always && a.Literal is { } aOnly) objective.AddTerm(aOnly, backToBackWeight);
                else if (a.Literal is { } la && b.Literal is { } lb)
                    objective.AddTerm(And(la, lb, $"b2b_p{p.Id}_{pair.Second.Friday:yyyyMMdd}"), backToBackWeight);
            }
        }
    }
}
