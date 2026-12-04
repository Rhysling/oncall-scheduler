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

/// <summary>Builds a CP-SAT model for one month from a <see cref="ScheduleProblem"/> and solves it.</summary>
public static partial class CpSatScheduler
{
    public static SolveResult Solve(ScheduleProblem problem, SolverOptions? options = null)
    {
        options ??= new SolverOptions();
        var errors = problem.Validate();
        if (errors.Count > 0)
            return new SolveResult(SolveStatus.Invalid, [], null, null, TimeSpan.Zero, errors);

        var model = new CpModel();
        var days = problem.Days.ToList();

        // x[p,f,d] exists only where the assignment is allowed: coverage needed, not Forbidden, not Cannot.
        var x = new Dictionary<(int P, int F, DateOnly D), BoolVar>();
        foreach (var p in problem.Providers)
        foreach (var f in problem.Facilities)
        foreach (var d in days)
            if (problem.RequiresCoverage(f.Id, d) && problem.IsEligible(p.Id, f.Id, d))
                x[(p.Id, f.Id, d)] = model.NewBoolVar($"x_p{p.Id}_f{f.Id}_{d:yyyyMMdd}");

        var byFacilityDay = x.ToLookup(kv => (kv.Key.F, kv.Key.D), kv => (ILiteral)kv.Value);
        var byProviderDay = x.ToLookup(kv => (kv.Key.P, kv.Key.D), kv => kv.Value);

        // Hard: each facility-day needing coverage has exactly one provider.
        foreach (var f in problem.Facilities)
        foreach (var d in days)
            if (problem.RequiresCoverage(f.Id, d))
                model.AddExactlyOne(byFacilityDay[(f.Id, d)]); // empty → infeasible, as it should be

        // Hard: a provider covers at most one facility per day; exactly one on Must dates.
        foreach (var p in problem.Providers)
        foreach (var d in days)
        {
            var lits = byProviderDay[(p.Id, d)].Cast<ILiteral>().ToList();
            if (problem.DatePreferenceOf(p.Id, d) == DatePreference.Must)
                model.AddExactlyOne(lits);
            else if (lits.Count > 1)
                model.AddAtMostOne(lits);
        }

        // Hard: pinned assignments stay. A pin that breaks another hard rule has no variable → infeasible
        // (the explainer then names the pin and the rule it collides with).
        foreach (var pin in problem.Pins)
        {
            if (x.TryGetValue((pin.ProviderId, pin.FacilityId, pin.Date), out var v)) model.Add(v == 1);
            else model.AddBoolOr([]);
        }

        // Objective: the same per-term costs the Evaluator uses (CostModel).
        var objective = LinearExpr.NewBuilder();
        foreach (var ((p, f, d), v) in x)
        {
            var cost = CostModel.FacilityPreferenceCost(problem, p, f) + CostModel.AvoidedDateCost(problem, p, d);
            if (cost != 0) objective.AddTerm(v, cost);
        }
        foreach (var p in problem.Providers)
        foreach (var d in days)
        {
            // Missed preferred date costs c when the provider is not working that day: c · (1 − Σ_f x[p,f,d]).
            var c = CostModel.MissedPreferredDateCost(problem, p.Id, d);
            if (c == 0) continue;
            objective.Add(c);
            foreach (var v in byProviderDay[(p.Id, d)]) objective.AddTerm(v, -c);
        }

        // Balancing: dev_p = |Scale·(history_p + Σ matching x) − target_p| exactly (not just ≥), so the objective
        // equals the Evaluator's score for any solution, including non-optimal ones at a time limit.
        foreach (var rule in Balancing.ActiveRules(problem))
        {
            var targets = Balancing.Targets(problem, rule);
            if (targets.Count == 0) continue;
            var matchingDays = days.Where(d => Balancing.Matches(problem, rule.Filter, d)).ToList();
            var deviations = new List<IntVar>();
            long maxUpper = 0;
            foreach (var t in targets)
            {
                var count = LinearExpr.NewBuilder();
                foreach (var d in matchingDays)
                foreach (var v in byProviderDay[(t.ProviderId, d)])
                    count.AddTerm(v, Balancing.Scale);
                count.Add(Balancing.Scale * t.HistoryCount - t.TargetTenths);

                var upper = Balancing.Scale * (t.HistoryCount + matchingDays.Count) + t.TargetTenths;
                maxUpper = Math.Max(maxUpper, upper);
                var dev = model.NewIntVar(0, upper, $"dev_{rule.Name}_p{t.ProviderId}");
                model.AddAbsEquality(dev, count);
                deviations.Add(dev);
                objective.AddTerm(dev, rule.Weight);
            }
            var worst = model.NewIntVar(0, maxUpper, $"maxdev_{rule.Name}");
            model.AddMaxEquality(worst, deviations);
            objective.AddTerm(worst, rule.Weight);
        }

        AddWeekendRules(problem, model, x, byProviderDay, objective);
        AddAdHocRules(problem, model, byProviderDay, objective);

        model.Minimize(objective);

        var solver = new CpSolver
        {
            StringParameters = $"max_time_in_seconds:{options.TimeLimitSeconds} num_workers:{options.Workers}",
        };
        var sw = Stopwatch.StartNew();
        var status = solver.Solve(model);
        sw.Stop();

        var mapped = status switch
        {
            CpSolverStatus.Optimal => SolveStatus.Optimal,
            CpSolverStatus.Feasible => SolveStatus.Feasible,
            CpSolverStatus.Infeasible => SolveStatus.Infeasible,
            CpSolverStatus.ModelInvalid => SolveStatus.Invalid,
            _ => SolveStatus.Unknown,
        };
        if (mapped == SolveStatus.Infeasible && options.ExplainInfeasibility)
        {
            sw.Start(); // include the explanation time
            var conflicts = InfeasibilityExplainer.Explain(problem);
            sw.Stop();
            return new SolveResult(mapped, [], null, null, sw.Elapsed, []) { Conflicts = conflicts };
        }
        if (mapped is not (SolveStatus.Optimal or SolveStatus.Feasible))
            return new SolveResult(mapped, [], null, null, sw.Elapsed,
                mapped == SolveStatus.Invalid ? [model.Validate()] : []);

        var assignments = x.Where(kv => solver.BooleanValue(kv.Value))
            .Select(kv => new Assignment(kv.Key.F, kv.Key.D, kv.Key.P))
            .OrderBy(a => a.Date).ThenBy(a => a.FacilityId)
            .ToList();

        return new SolveResult(mapped, assignments,
            (long)Math.Round(solver.ObjectiveValue), (long)Math.Round(solver.BestObjectiveBound), sw.Elapsed, []);
    }

    /// <summary>
    /// Weekend handoffs and back-to-back weekends. Every AND/OR is modeled exactly (not just bounded), so the
    /// objective equals the Evaluator's score for any solution. History days enter as constants.
    /// </summary>
    private static void AddWeekendRules(ScheduleProblem problem, CpModel model,
        Dictionary<(int P, int F, DateOnly D), BoolVar> x, ILookup<(int, DateOnly), BoolVar> byProviderDay,
        LinearExprBuilder objective)
    {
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
                    var vars = WeekendRules.CurrentDays(problem, w).SelectMany(d => byProviderDay[(providerId, d)]).ToList();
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
            foreach (var p in problem.Providers)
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
