using Google.OrTools.Sat;
using OnCall.Domain;
using OnCall.Domain.Scoring;

namespace OnCall.Solver;

public static partial class CpSatScheduler
{
    /// <summary>
    /// Ad hoc rules from <see cref="AdHocChecks.For"/>. Hard checks become constraints; soft checks add their unit
    /// cost per exact occurrence (ANDs and max(0, …) are modeled exactly, so the objective equals the Evaluator).
    /// Day-of-week rules need nothing here: they already flow through the date preferences.
    /// </summary>
    private static void AddAdHocRules(ScheduleProblem problem, CpModel model,
        ILookup<(int, DateOnly), BoolVar> byProviderDay, LinearExprBuilder objective)
    {
        var checks = AdHocChecks.For(problem);
        if (checks.Count == 0) return;

        // works(p, d) as one literal: null when the provider cannot work that day at all.
        var worksCache = new Dictionary<(int, DateOnly), BoolVar?>();
        BoolVar? Works(int providerId, DateOnly d)
        {
            if (worksCache.TryGetValue((providerId, d), out var cached)) return cached;
            var vars = byProviderDay[(providerId, d)].ToList();
            BoolVar? result = vars.Count switch
            {
                0 => null,
                1 => vars[0],
                _ => model.NewBoolVar($"works_p{providerId}_{d:yyyyMMdd}"),
            };
            if (vars.Count > 1) model.Add(result! == LinearExpr.Sum(vars)); // at most one facility per day
            return worksCache[(providerId, d)] = result;
        }

        BoolVar AllOf(IReadOnlyList<ILiteral> literals, string name)
        {
            var y = model.NewBoolVar(name);
            foreach (var l in literals) model.AddImplication(y, l);
            model.AddBoolOr(literals.Select(l => l.Not()).Append(y));
            return y;
        }

        var n = 0;
        foreach (var check in checks)
        {
            var hard = check.Strength == RuleStrength.Hard;
            var unit = AdHocChecks.UnitCost(problem, check);
            var name = $"adhoc{check.Rule.Id}_{n++}";

            switch (check)
            {
                case BothWorkCheck c:
                {
                    if (Works(c.Apart.ProviderA, c.Date) is not { } a || Works(c.Apart.ProviderB, c.Date) is not { } b) break;
                    if (hard) model.AddBoolOr([a.Not(), b.Not()]);
                    else objective.AddTerm(AllOf([a, b], name), unit);
                    break;
                }
                case WorksWithoutCheck c:
                {
                    if (Works(c.Requires.ProviderId, c.Date) is not { } b) break;
                    var a = Works(c.Requires.RequiredProviderId, c.Date);
                    if (hard)
                    {
                        if (a is null) model.AddBoolOr([b.Not()]);
                        else model.AddImplication(b, a);
                    }
                    else objective.AddTerm(a is null ? b : AllOf([b, a.Not()], name), unit);
                    break;
                }
                case ConsecutiveCheck c:
                {
                    var lits = c.CurrentDays.Select(d => Works(c.ProviderId, d)).ToList();
                    if (lits.Any(l => l is null)) break; // a day they cannot work: the window can't be broken
                    var present = lits.Select(l => (ILiteral)l!).ToList();
                    if (hard) model.Add(LinearExpr.Sum(lits.Select(l => l!)) <= c.Consecutive.MaxDays - c.HistoryWorked);
                    else objective.AddTerm(present.Count == 1 ? lits[0]! : AllOf(present, name), unit);
                    break;
                }
                case MonthlyCountCheck c:
                {
                    var vars = problem.Days.SelectMany(d => byProviderDay[(c.Limit.ProviderId, d)]).ToList();
                    var count = LinearExpr.Sum(vars);
                    if (hard)
                    {
                        if (c.Limit.MaxDays is { } max) model.Add(count <= max);
                        if (c.Limit.MinDays is { } min) model.Add(count >= min);
                        break;
                    }
                    var days = problem.Days.Count();
                    if (c.Limit.MaxDays is { } softMax)
                    {
                        var over = model.NewIntVar(0, days, $"{name}_over");
                        model.AddMaxEquality(over, [count - softMax, LinearExpr.Constant(0)]);
                        objective.AddTerm(over, unit);
                    }
                    if (c.Limit.MinDays is { } softMin)
                    {
                        var under = model.NewIntVar(0, softMin, $"{name}_under");
                        model.AddMaxEquality(under, [softMin - count, LinearExpr.Constant(0)]);
                        objective.AddTerm(under, unit);
                    }
                    break;
                }
            }
        }
    }
}
