using OnCall.Domain;
using OnCall.Domain.Scoring;

namespace OnCall.Domain.Tests;

public class AdHocRulesTests
{
    // February 2027: Mon Feb 1 … Sun Feb 28.
    private static readonly DateOnly Feb1 = new(2027, 2, 1);
    private static readonly DateOnly Wed3 = new(2027, 2, 3);

    /// <summary>Only ad hoc rules (plus date preferences, which day-of-week rules feed) carry cost.</summary>
    private static readonly ScoringWeights AdHocOnly = new(
        FacilityPreference: 0, BalanceTotalMonth: 0, BalanceTotalRolling: 0, BalanceWeekendRolling: 0,
        BalanceHolidayRolling: 0, WeekendHandoff: 0, BackToBackWeekends: 0);

    private static ScheduleProblem Problem(IReadOnlyList<AdHocRule> rules,
        Dictionary<(int, DateOnly), int>? datePrefs = null, IReadOnlyList<Assignment>? history = null) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(3, "Charlie", "CHA")],
        Facilities = [new(10, "North", "NOR"), new(11, "South", "SOU")],
        DatePreferences = datePrefs ?? [],
        History = history ?? [],
        AdHocRules = rules,
        Weights = AdHocOnly,
    };

    /// <summary>North and South each day: provider ids chosen by the functions.</summary>
    private static List<Assignment> Schedule(ScheduleProblem p, Func<DateOnly, int> north, Func<DateOnly, int> south) =>
        p.Days.SelectMany(d => new[] { new Assignment(10, d, north(d)), new Assignment(11, d, south(d)) }).ToList();

    private static int Cost(EvaluationResult r, string rule) => r.CostByRule.GetValueOrDefault(rule);

    // ---- 1. Day of week ----

    [Fact]
    public void Day_of_week_rule_sets_the_preference_on_matching_days_only()
    {
        var p = Problem([new DayOfWeekRule(1, new HashSet<DayOfWeek> { DayOfWeek.Wednesday }, DatePreference.Forbidden) { Id = 7 }]);
        Assert.Equal(DatePreference.Forbidden, p.DatePreferenceOf(1, Wed3));
        Assert.Equal(DatePreference.Neutral, p.DatePreferenceOf(1, Feb1));
        Assert.Equal(7, p.WeeklyRuleFor(1, Wed3)!.Id);
        Assert.False(p.IsEligible(1, 10, Wed3));
    }

    [Fact]
    public void Date_entry_overrides_day_of_week_rule()
    {
        var p = Problem([new DayOfWeekRule(1, new HashSet<DayOfWeek> { DayOfWeek.Wednesday }, DatePreference.Forbidden) { Id = 7 }],
            datePrefs: new() { [(1, Wed3)] = DatePreference.Prefer });
        Assert.Equal(DatePreference.Prefer, p.DatePreferenceOf(1, Wed3));
        Assert.Null(p.WeeklyRuleFor(1, Wed3));
    }

    [Fact]
    public void Rules_respect_date_range_and_enabled_flag()
    {
        var p = Problem([
            new DayOfWeekRule(1, new HashSet<DayOfWeek> { DayOfWeek.Wednesday }, DatePreference.Avoid) { Id = 1, From = Wed3.AddDays(7) },
            new DayOfWeekRule(2, new HashSet<DayOfWeek> { DayOfWeek.Wednesday }, DatePreference.Avoid) { Id = 2, Enabled = false },
        ]);
        Assert.Equal(DatePreference.Neutral, p.DatePreferenceOf(1, Wed3));
        Assert.Equal(DatePreference.Avoid, p.DatePreferenceOf(1, Wed3.AddDays(7)));
        Assert.Equal(DatePreference.Neutral, p.DatePreferenceOf(2, Wed3.AddDays(7)));
    }

    [Fact]
    public void Forbidden_from_a_weekly_rule_names_the_rule()
    {
        var p = Problem([new DayOfWeekRule(1, new HashSet<DayOfWeek> { DayOfWeek.Wednesday }, DatePreference.Forbidden) { Id = 7 }]);
        var r = Evaluator.Evaluate(p, Schedule(p, _ => 1, _ => 2));
        Assert.Contains(r.Violations, v => v.Rule == Rules.ForbiddenDate && v.Description.Contains("weekly rule 7"));
    }

    [Fact]
    public void Weekly_rules_making_a_day_both_must_and_forbidden_are_rejected()
    {
        var wed = new HashSet<DayOfWeek> { DayOfWeek.Wednesday };
        var p = Problem([
            new DayOfWeekRule(1, wed, DatePreference.Must) { Id = 1 },
            new DayOfWeekRule(1, wed, DatePreference.Forbidden) { Id = 2 },
        ]);
        Assert.Contains(p.Validate(), e => e.Contains("both Must and Forbidden"));
    }

    // ---- 2. Keep apart ----

    [Fact]
    public void Keep_apart_costs_per_day_both_work_scaled_by_strength()
    {
        // Alpha at North daily, Bravo at South on Mon–Wed only (Charlie otherwise): 12 shared days in Feb.
        var p = Problem([new KeepApartRule(1, 2, RuleStrength.Strong) { Id = 1 }]);
        var schedule = Schedule(p, _ => 1, d => d.DayOfWeek is DayOfWeek.Monday or DayOfWeek.Tuesday or DayOfWeek.Wednesday ? 2 : 3);
        Assert.Equal(12 * 2 * 10, Cost(Evaluator.Evaluate(p, schedule), Rules.KeepApart));
    }

    [Fact]
    public void Keep_apart_weekday_filter_limits_the_days_checked()
    {
        var p = Problem([new KeepApartRule(1, 2, RuleStrength.Mild, new HashSet<DayOfWeek> { DayOfWeek.Monday }) { Id = 1 }]);
        Assert.Equal(4 * 10, Cost(Evaluator.Evaluate(p, Schedule(p, _ => 1, _ => 2)), Rules.KeepApart)); // 4 Mondays
    }

    [Fact]
    public void Hard_keep_apart_is_a_violation()
    {
        var p = Problem([new KeepApartRule(1, 2, RuleStrength.Hard) { Id = 1 }]);
        var r = Evaluator.Evaluate(p, Schedule(p, _ => 1, d => d == Feb1 ? 2 : 3));
        Assert.Single(r.Violations, v => v.Rule == Rules.KeepApart);
        Assert.Equal(0, Cost(r, Rules.KeepApart));
    }

    // ---- 3. Requires ----

    [Fact]
    public void Requires_is_one_directional()
    {
        // Charlie requires Alpha. Charlie works Feb 1 (Alpha off) → 1 occurrence. Alpha working alone is fine.
        var p = Problem([new RequiresRule(3, 1, RuleStrength.Mild) { Id = 1 }]);
        var schedule = Schedule(p, d => d == Feb1 ? 3 : 1, _ => 2);
        Assert.Equal(10, Cost(Evaluator.Evaluate(p, schedule), Rules.Requires));
    }

    // ---- 4. Consecutive days ----

    [Fact]
    public void Consecutive_costs_per_day_beyond_the_limit()
    {
        // Alpha at North Feb 1–5 (5 in a row), limit 3 → 2 days too many.
        var p = Problem([new ConsecutiveDaysRule(1, 3, RuleStrength.Mild) { Id = 1 }]);
        var schedule = Schedule(p, d => d.Day <= 5 ? 1 : (d.Day % 2 == 0 ? 2 : 3), d => d.Day <= 5 ? 2 : (d.Day % 2 == 0 ? 3 : 2));
        var r = Evaluator.Evaluate(p, schedule);
        Assert.Equal(2, r.Costs.Count(c => c.Rule == Rules.ConsecutiveDays && c.ProviderId == 1));
    }

    [Fact]
    public void Consecutive_streak_continues_from_history()
    {
        // Alpha worked Jan 30–31; working Feb 1–2 makes 4 in a row, limit 3 → 1 day too many.
        var history = new[] { new Assignment(10, new DateOnly(2027, 1, 30), 1), new Assignment(10, new DateOnly(2027, 1, 31), 1) };
        var p = Problem([new ConsecutiveDaysRule(null, 3, RuleStrength.Mild) { Id = 1 }], history: history);
        var schedule = Schedule(p, d => d.Day <= 2 ? 1 : (d.Day % 2 == 0 ? 2 : 3), d => d.Day <= 2 ? 2 : (d.Day % 2 == 0 ? 3 : 2));
        var alpha = Evaluator.Evaluate(p, schedule).Costs.Where(c => c.Rule == Rules.ConsecutiveDays && c.ProviderId == 1).ToList();
        Assert.Single(alpha);
        Assert.Contains("Jan 30–Feb 2", alpha[0].Description);
    }

    [Fact]
    public void Provider_specific_consecutive_rule_replaces_the_everyone_rule()
    {
        var p = Problem([
            new ConsecutiveDaysRule(null, 2, RuleStrength.Mild) { Id = 1 },
            new ConsecutiveDaysRule(1, 5, RuleStrength.Mild) { Id = 2 },
        ]);
        var checks = AdHocChecks.For(p).OfType<ConsecutiveCheck>().ToList();
        Assert.All(checks.Where(c => c.ProviderId == 1), c => Assert.Equal(2, c.Rule.Id));
        Assert.All(checks.Where(c => c.ProviderId != 1), c => Assert.Equal(1, c.Rule.Id));
    }

    // ---- 5. Monthly limits ----

    [Fact]
    public void Monthly_limit_costs_per_day_outside_the_range()
    {
        // Alpha every day at North: 28 days vs max 20 → 8 over. Bravo every day at South vs min 30 → 2 under.
        var p = Problem([
            new MonthlyLimitRule(1, null, 20, RuleStrength.Mild) { Id = 1 },
            new MonthlyLimitRule(2, 30, null, RuleStrength.Strong) { Id = 2 },
        ]);
        var r = Evaluator.Evaluate(p, Schedule(p, _ => 1, _ => 2));
        Assert.Equal(8 * 10 + 2 * 20, Cost(r, Rules.MonthlyLimit));
    }

    [Fact]
    public void Validate_rejects_malformed_rules()
    {
        var p = Problem([
            new KeepApartRule(1, 1, RuleStrength.Mild) { Id = 1 },
            new RequiresRule(2, 99, RuleStrength.Mild) { Id = 2 },
            new ConsecutiveDaysRule(null, 0, RuleStrength.Mild) { Id = 3 },
            new MonthlyLimitRule(1, 10, 5, RuleStrength.Mild) { Id = 4 },
            new DayOfWeekRule(1, new HashSet<DayOfWeek>(), DatePreference.Neutral) { Id = 5 },
            new KeepApartRule(1, 2, RuleStrength.Mild) { Id = 5 },
        ]);
        var errors = p.Validate();
        Assert.Contains(errors, e => e.Contains("themselves"));
        Assert.Contains(errors, e => e.Contains("unknown provider 99"));
        Assert.Contains(errors, e => e.Contains("at least 1"));
        Assert.Contains(errors, e => e.Contains("minimum is above maximum"));
        Assert.Contains(errors, e => e.Contains("no weekdays"));
        Assert.Contains(errors, e => e.Contains("Duplicate ad hoc rule ids"));
    }
}
