using OnCall.Domain;
using OnCall.Domain.Scoring;

namespace OnCall.Domain.Tests;

public class BalancingTests
{
    // February 2027: Mon Feb 1 … Sun Feb 28. 28 days, 12 of them weekend days (Fri/Sat/Sun).
    private static readonly DateOnly Feb1 = new(2027, 2, 1);

    private static ScheduleProblem Problem(
        IReadOnlyList<FtePeriod>? fte = null,
        IReadOnlyList<Assignment>? history = null,
        IReadOnlySet<DateOnly>? holidays = null) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA")],
        Facilities = [new(10, "North", "NOR")],
        FtePeriods = fte ?? [],
        History = history ?? [],
        Holidays = holidays ?? new HashSet<DateOnly>(),
    };

    private static BalanceRule Rule(ScheduleProblem p, string name) => Balancing.ActiveRules(p).Single(r => r.Name == name);

    private static Dictionary<int, BalanceTarget> Targets(ScheduleProblem p, string rule) =>
        Balancing.Targets(p, Rule(p, rule), []).ToDictionary(t => t.ProviderId);

    /// <summary>Alpha on odd dates, Bravo on even dates: 14 days each, 6 weekend days each.</summary>
    private static List<Assignment> Alternating(ScheduleProblem p) =>
        p.Days.Select(d => new Assignment(10, d, d.Day % 2 == 1 ? 1 : 2)).ToList();

    [Fact]
    public void Full_time_providers_share_equally()
    {
        var t = Targets(Problem(), Rules.BalanceTotalMonth);
        Assert.Equal(140, t[1].TargetTenths);
        Assert.Equal(140, t[2].TargetTenths);
    }

    [Fact]
    public void Half_time_provider_gets_half_the_share()
    {
        var t = Targets(Problem(fte: [new FtePeriod(2, Feb1.AddYears(-1), null, 50)]), Rules.BalanceTotalMonth);
        Assert.Equal(187, t[1].TargetTenths); // 28 × 2/3 = 18.67
        Assert.Equal(93, t[2].TargetTenths);  // 28 × 1/3 = 9.33
    }

    [Fact]
    public void Provider_joining_mid_month_gets_a_prorated_share()
    {
        // Bravo active Feb 15–28 only: 14 of 28 days.
        var t = Targets(Problem(fte: [new FtePeriod(2, Feb1.AddDays(14), null, 100)]), Rules.BalanceTotalMonth);
        Assert.Equal(187, t[1].TargetTenths);
        Assert.Equal(93, t[2].TargetTenths);
    }

    [Fact]
    public void Rolling_window_counts_history_inside_the_window_only()
    {
        // Window for Feb 2027 is Dec 2026 – Feb 2027. Alpha worked 10 days in January; the October day is outside.
        var history = Enumerable.Range(1, 10).Select(i => new Assignment(10, new DateOnly(2027, 1, i), 1))
            .Append(new Assignment(10, new DateOnly(2026, 10, 1), 1))
            .ToList();
        var t = Targets(Problem(history: history), Rules.BalanceTotalRolling);
        Assert.Equal(10, t[1].HistoryCount);
        Assert.Equal(0, t[2].HistoryCount);
        Assert.Equal(190, t[1].TargetTenths); // (10 + 28) / 2 = 19
        Assert.Equal(190, t[2].TargetTenths);
    }

    [Fact]
    public void Window_does_not_reach_back_before_history_starts()
    {
        // No history: the 3-month window shrinks to February, so Alpha isn't treated as idle in Dec–Jan.
        var p = Problem(fte: [new FtePeriod(2, Feb1.AddDays(14), null, 100)]);
        var t = Targets(p, Rules.BalanceTotalRolling);
        Assert.Equal(187, t[1].TargetTenths);
        Assert.Equal(93, t[2].TargetTenths);

        // An explicit start date wins over the inferred one.
        var explicitStart = new ScheduleProblem
        {
            Year = 2027, Month = 2, Providers = p.Providers, Facilities = p.Facilities,
            HistoryStartsOn = new DateOnly(2026, 12, 1),
        };
        Assert.Equal(new DateOnly(2026, 12, 1), Rule(explicitStart, Rules.BalanceTotalRolling).WindowStart(explicitStart));
    }

    [Fact]
    public void Even_alternating_schedule_has_no_balancing_cost()
    {
        var p = Problem();
        var r = Evaluator.Evaluate(p, Alternating(p));
        Assert.True(r.IsFeasible);
        Assert.DoesNotContain(r.Costs, c => c.Rule.StartsWith("Balance"));
    }

    [Fact]
    public void Balancing_cost_is_weight_times_sum_of_deviations_plus_the_largest()
    {
        var p = Problem();
        var allAlpha = p.Days.Select(d => new Assignment(10, d, 1)).ToList();
        var r = Evaluator.Evaluate(p, allAlpha);

        // Month: 28 vs 14 and 0 vs 14 → deviations 140 + 140, largest 140, weight 1.
        Assert.Equal(1 * (140 + 140 + 140), r.CostByRule[Rules.BalanceTotalMonth]);
        // Rolling 3 months: no history, so the same deviations, weight 4.
        Assert.Equal(4 * (140 + 140 + 140), r.CostByRule[Rules.BalanceTotalRolling]);
        // Weekends: 12 vs 6 and 0 vs 6 → 60 + 60 + 60, weight 3.
        Assert.Equal(3 * (60 + 60 + 60), r.CostByRule[Rules.BalanceWeekendRolling]);
        Assert.False(r.CostByRule.ContainsKey(Rules.BalanceHolidayRolling)); // no holidays at all
    }

    [Fact]
    public void A_provider_gone_for_good_is_left_out_of_balancing()
    {
        // Charlie worked all of January at full time, then left for good; Alpha and Bravo alternate in February.
        var jan = Enumerable.Range(1, 31).Select(d => new Assignment(10, new DateOnly(2027, 1, d), 3)).ToList();
        var p = new ScheduleProblem
        {
            Year = 2027,
            Month = 2,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(3, "Charlie", "CHA")],
            Facilities = [new(10, "North", "NOR")],
            FtePeriods = [new FtePeriod(3, new(2026, 1, 1), new(2027, 1, 31), 100)],
            History = jan,
            HistoryStartsOn = new(2027, 1, 1),
        };
        Assert.True(p.IsDeparting(3));
        Assert.False(p.IsDeparting(1)); // no FTE periods → always active

        var r = Evaluator.Evaluate(p, Alternating(p));
        // Charlie is not balanced at all: no rolling item names them, as a deviation or as the largest.
        Assert.DoesNotContain(r.Costs.Where(c => c.Rule == Rules.BalanceTotalRolling), c => c.ProviderId == 3);
        // With Charlie's surplus gone, Alpha and Bravo alternate evenly, so nothing is left to balance.
        Assert.False(r.CostByRule.ContainsKey(Rules.BalanceTotalRolling));
    }

    [Fact]
    public void A_provider_away_this_month_but_returning_is_still_balanced()
    {
        // Charlie worked all January, is away in February, returns in March: still balanced, but not the largest.
        var jan = Enumerable.Range(1, 31).Select(d => new Assignment(10, new DateOnly(2027, 1, d), 3)).ToList();
        var p = new ScheduleProblem
        {
            Year = 2027,
            Month = 2,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(3, "Charlie", "CHA")],
            Facilities = [new(10, "North", "NOR")],
            FtePeriods =
            [
                new FtePeriod(3, new(2026, 1, 1), new(2027, 1, 31), 100),
                new FtePeriod(3, new(2027, 3, 1), null, 100),
            ],
            History = jan,
            HistoryStartsOn = new(2027, 1, 1),
        };
        Assert.False(p.IsDeparting(3));

        var r = Evaluator.Evaluate(p, Alternating(p));
        var rolling = r.Costs.Where(c => c.Rule == Rules.BalanceTotalRolling).ToList();
        Assert.Contains(rolling, c => c.ProviderId == 3 && !c.Description.StartsWith("Largest")); // still scored
        var largest = Assert.Single(rolling, c => c.Description.StartsWith("Largest"));
        Assert.NotEqual(3, largest.ProviderId); // but their frozen deviation is not the extra push
    }

    [Fact]
    public void A_provider_leaving_mid_month_is_departing_and_gets_no_share()
    {
        // Takagi-style: a heavy history, but their FTE ends on the 12th of the scheduled month with no return.
        var dec = Enumerable.Range(1, 31).Select(d => new Assignment(10, new DateOnly(2026, 12, d), 2)).ToList();
        var p = new ScheduleProblem
        {
            Year = 2027,
            Month = 1,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Takagi", "TAK")],
            Facilities = [new(10, "North", "NOR")],
            FtePeriods = [new FtePeriod(2, new(2026, 1, 1), new(2027, 1, 12), 100)],
            History = dec,
            HistoryStartsOn = new(2026, 12, 1),
        };
        Assert.True(p.IsDeparting(2));

        // The rolling window shares out among Alpha only; Takagi has no target and their history is not counted.
        var targets = Balancing.Targets(p, Rule(p, Rules.BalanceTotalRolling), []);
        Assert.Contains(targets, t => t.ProviderId == 1);
        Assert.DoesNotContain(targets, t => t.ProviderId == 2);
    }

    [Fact]
    public void Friday_holiday_counts_as_both_holiday_and_weekend()
    {
        var friday = new DateOnly(2027, 2, 5);
        var p = Problem(holidays: new HashSet<DateOnly> { friday });
        var schedule = new[] { new Assignment(10, friday, 1) };

        var holiday = Balancing.Measure(p, Rule(p, Rules.BalanceHolidayRolling), schedule).Single(x => x.ProviderId == 1);
        var weekend = Balancing.Measure(p, Rule(p, Rules.BalanceWeekendRolling), schedule).Single(x => x.ProviderId == 1);
        Assert.Equal(1, holiday.Count);
        Assert.Equal(1, weekend.Count);
    }

    [Fact]
    public void Assignment_outside_fte_periods_is_a_violation()
    {
        var p = Problem(fte: [new FtePeriod(2, Feb1.AddDays(14), null, 100)]);
        var schedule = Alternating(p); // Bravo on Feb 2, before joining
        Assert.Contains(Rules.ProviderInactive, Evaluator.Evaluate(p, schedule).Violations.Select(v => v.Rule));
    }

    [Fact]
    public void Validate_rejects_weekend_holidays_overlapping_fte_periods_and_history_in_the_month()
    {
        var p = Problem(
            fte: [new FtePeriod(1, Feb1, null, 100), new FtePeriod(1, Feb1.AddDays(10), null, 50)],
            history: [new Assignment(10, Feb1, 1)],
            holidays: new HashSet<DateOnly> { new(2027, 2, 6) }); // a Saturday
        var errors = p.Validate();
        Assert.Contains(errors, e => e.Contains("overlap"));
        Assert.Contains(errors, e => e.Contains("Saturday"));
        Assert.Contains(errors, e => e.Contains("History"));
    }
}
