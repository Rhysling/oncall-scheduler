using OnCall.Domain;
using OnCall.Domain.Scoring;
using OnCall.Solver;

namespace OnCall.Solver.Tests;

public class AdHocSolverTests
{
    private static readonly SolverOptions Options = new(TimeLimitSeconds: 20);
    private static readonly DateOnly Feb1 = new(2027, 2, 1);

    private static ScheduleProblem Problem(IReadOnlyList<AdHocRule> rules, int providers = 3, int facilities = 2,
        Dictionary<(int, DateOnly), int>? datePrefs = null, IReadOnlyList<Assignment>? history = null) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = Enumerable.Range(1, providers).Select(i => new Provider(i, $"P{i}", $"P{i}")).ToList(),
        Facilities = Enumerable.Range(10, facilities).Select(i => new Facility(i, $"F{i}", $"F{i}")).ToList(),
        DatePreferences = datePrefs ?? [],
        History = history ?? [],
        AdHocRules = rules,
    };

    private static SolveResult SolveChecked(ScheduleProblem p)
    {
        var result = CpSatScheduler.Solve(p, Options);
        Assert.Equal(SolveStatus.Optimal, result.Status);
        var eval = Evaluator.Evaluate(p, result.Assignments);
        Assert.Empty(eval.Violations);
        Assert.Equal(result.ObjectiveValue, eval.TotalCost);
        return result;
    }

    private static bool Works(SolveResult r, int providerId, DateOnly d) => r.Assignments.Any(a => a.ProviderId == providerId && a.Date == d);

    [Fact]
    public void Weekly_forbidden_day_is_never_assigned()
    {
        var r = SolveChecked(Problem([new DayOfWeekRule(1, new HashSet<DayOfWeek> { DayOfWeek.Wednesday }, DatePreference.Forbidden) { Id = 1 }]));
        Assert.DoesNotContain(r.Assignments, a => a.ProviderId == 1 && a.Date.DayOfWeek == DayOfWeek.Wednesday);
    }

    [Fact]
    public void Hard_keep_apart_is_respected()
    {
        var p = Problem([new KeepApartRule(1, 2, RuleStrength.Hard) { Id = 1 }]);
        var r = SolveChecked(p);
        Assert.DoesNotContain(p.Days, d => Works(r, 1, d) && Works(r, 2, d));
    }

    [Fact]
    public void Hard_requires_is_respected()
    {
        var p = Problem([new RequiresRule(3, 1, RuleStrength.Hard) { Id = 1 }]);
        var r = SolveChecked(p);
        Assert.All(p.Days.Where(d => Works(r, 3, d)), d => Assert.True(Works(r, 1, d)));
    }

    [Fact]
    public void Hard_consecutive_limit_is_respected_including_history()
    {
        // P1 worked Jan 29–31; with a hard limit of 3, P1 cannot work Feb 1.
        var history = Enumerable.Range(29, 3).Select(day => new Assignment(10, new DateOnly(2027, 1, day), 1)).ToList();
        var p = Problem([new ConsecutiveDaysRule(null, 3, RuleStrength.Hard) { Id = 1 }], providers: 2, facilities: 1, history: history);
        var r = SolveChecked(p);
        Assert.False(Works(r, 1, Feb1));
        var days = p.Days.ToList();
        for (var i = 3; i < days.Count; i++)
            Assert.False(Enumerable.Range(i - 3, 4).All(j => Works(r, 1, days[j])) || Enumerable.Range(i - 3, 4).All(j => Works(r, 2, days[j])));
    }

    [Fact]
    public void Hard_monthly_maximum_is_respected()
    {
        var r = SolveChecked(Problem([new MonthlyLimitRule(1, null, 5, RuleStrength.Hard) { Id = 1 }], providers: 2, facilities: 1));
        Assert.True(r.Assignments.Count(a => a.ProviderId == 1) <= 5);
    }

    [Fact]
    public void Soft_rules_trade_off_against_each_other_and_match_the_evaluator()
    {
        SolveChecked(Problem([
            new ConsecutiveDaysRule(null, 2, RuleStrength.Strong) { Id = 1 },
            new KeepApartRule(1, 2, RuleStrength.Mild) { Id = 2 },
            new RequiresRule(3, 2, RuleStrength.Mild) { Id = 3 },
            new MonthlyLimitRule(1, 12, 14, RuleStrength.Mild) { Id = 4 },
        ]));
    }

    [Fact]
    public void Conflict_explanation_includes_hard_ad_hoc_rules()
    {
        // Both must work Feb 1 (two facilities, so that alone is fine), but they must be kept apart.
        var p = Problem([new KeepApartRule(1, 2, RuleStrength.Hard) { Id = 9 }],
            datePrefs: new() { [(1, Feb1)] = DatePreference.Must, [(2, Feb1)] = DatePreference.Must });
        var result = CpSatScheduler.Solve(p, Options);
        Assert.Equal(SolveStatus.Infeasible, result.Status);
        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal(3, conflict.Items.Count);
        Assert.Contains(conflict.Items, i => i.Kind == ConflictKind.KeepApart && i.RuleId == 9);
    }

    [Fact]
    public void Conflict_explanation_names_the_weekly_rule_behind_a_forbidden_day()
    {
        // One provider, one facility; the provider never works Wednesdays → Wednesdays can't be covered.
        var p = Problem([new DayOfWeekRule(1, new HashSet<DayOfWeek> { DayOfWeek.Wednesday }, DatePreference.Forbidden) { Id = 4 }],
            providers: 1, facilities: 1);
        var result = CpSatScheduler.Solve(p, Options);
        Assert.Equal(SolveStatus.Infeasible, result.Status);
        Assert.Contains(result.Conflicts.SelectMany(c => c.Items), i => i.Kind == ConflictKind.Forbidden && i.RuleId == 4);
    }

    [Fact]
    public void Conflict_explanation_reports_impossible_monthly_minimums()
    {
        // 28 days at one facility can't give two providers 20 each.
        var p = Problem([
            new MonthlyLimitRule(1, 20, null, RuleStrength.Hard) { Id = 1 },
            new MonthlyLimitRule(2, 20, null, RuleStrength.Hard) { Id = 2 },
        ], providers: 2, facilities: 1);
        var result = CpSatScheduler.Solve(p, Options);
        Assert.Equal(SolveStatus.Infeasible, result.Status);
        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal([ConflictKind.MonthlyLimit, ConflictKind.MonthlyLimit], conflict.Items.Select(i => i.Kind).ToArray());
    }
}
