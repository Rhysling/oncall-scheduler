using OnCall.Domain;
using OnCall.Domain.Scoring;

namespace OnCall.Domain.Tests;

public class WeekendRulesTests
{
    /// <summary>Only the weekend rules, so costs are easy to read.</summary>
    internal static readonly ScoringWeights WeekendOnly = new(
        DatePreference: 0, FacilityPreference: 0,
        BalanceTotalMonth: 0, BalanceTotalRolling: 0, BalanceWeekendRolling: 0, BalanceHolidayRolling: 0,
        WeekendHandoff: 20, BackToBackWeekends: 40);

    private static ScheduleProblem Problem(int year, int month,
        IReadOnlyList<Assignment>? history = null, IReadOnlySet<(int, DateOnly)>? noCoverage = null) => new()
    {
        Year = year,
        Month = month,
        Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(3, "Charlie", "CHA")],
        Facilities = [new(10, "North", "NOR")],
        History = history ?? [],
        NoCoverageNeeded = noCoverage ?? new HashSet<(int, DateOnly)>(),
        Weights = WeekendOnly,
    };

    /// <summary>Everything to Charlie except the given days.</summary>
    private static List<Assignment> Schedule(ScheduleProblem p, Dictionary<DateOnly, int> who) =>
        p.Days.Where(d => p.RequiresCoverage(10, d))
            .Select(d => new Assignment(10, d, who.GetValueOrDefault(d, 3)))
            .ToList();

    private static int Cost(EvaluationResult r, string rule) => r.CostByRule.GetValueOrDefault(rule);

    // February 2027: Feb 1 is a Monday; weekends Feb 5–7, 12–14, 19–21, 26–28.
    private static readonly DateOnly Fri5 = new(2027, 2, 5);

    [Fact]
    public void Whole_weekend_with_one_provider_has_no_handoff()
    {
        var p = Problem(2027, 2);
        var r = Evaluator.Evaluate(p, Schedule(p, new() { [Fri5] = 1, [Fri5.AddDays(1)] = 1, [Fri5.AddDays(2)] = 1 }));
        Assert.Equal(0, Cost(r, Rules.WeekendHandoff));
    }

    [Fact]
    public void Each_provider_change_within_a_weekend_is_a_handoff()
    {
        var p = Problem(2027, 2);
        // Fri Alpha, Sat Bravo, Sun Alpha → two handoffs. (Thursday/Monday changes don't count.)
        var r = Evaluator.Evaluate(p, Schedule(p, new() { [Fri5] = 1, [Fri5.AddDays(1)] = 2, [Fri5.AddDays(2)] = 1 }));
        Assert.Equal(2 * 20, Cost(r, Rules.WeekendHandoff));
    }

    [Fact]
    public void Same_provider_on_friday_and_sunday_but_not_saturday_is_a_split_weekend()
    {
        var p = Problem(2027, 2);
        var split = Evaluator.Evaluate(p, Schedule(p, new() { [Fri5] = 1, [Fri5.AddDays(1)] = 2, [Fri5.AddDays(2)] = 1 }));
        var cost = Assert.Single(split.Costs, c => c.Rule == Rules.SplitWeekend);
        Assert.Equal((1, 60), (cost.ProviderId, cost.Cost));

        // Two days together, the third to someone else: no split, only the one handoff.
        foreach (var (fri, sat, sun) in new[] { (1, 1, 2), (2, 1, 1) })
        {
            var r = Evaluator.Evaluate(p, Schedule(p, new() { [Fri5] = fri, [Fri5.AddDays(1)] = sat, [Fri5.AddDays(2)] = sun }));
            Assert.Equal(0, Cost(r, Rules.SplitWeekend));
            Assert.Equal(20, Cost(r, Rules.WeekendHandoff));
        }

        // Three different providers: two handoffs, not a split.
        var three = Evaluator.Evaluate(p, Schedule(p, new() { [Fri5] = 1, [Fri5.AddDays(1)] = 2, [Fri5.AddDays(2)] = 3 }));
        Assert.Equal(0, Cost(three, Rules.SplitWeekend));
    }

    [Fact]
    public void Split_weekend_counts_a_friday_from_history()
    {
        var p = Problem(2027, 5, history: [new Assignment(10, new DateOnly(2027, 4, 30), 1)]);
        var r = Evaluator.Evaluate(p, Schedule(p, new() { [new DateOnly(2027, 5, 1)] = 2, [new DateOnly(2027, 5, 2)] = 1 }));
        Assert.Equal(60, Cost(r, Rules.SplitWeekend));
    }

    [Fact]
    public void Closed_day_breaks_no_split_weekend()
    {
        var p = Problem(2027, 2, noCoverage: new HashSet<(int, DateOnly)> { (10, Fri5.AddDays(1)) });
        var r = Evaluator.Evaluate(p, Schedule(p, new() { [Fri5] = 1, [Fri5.AddDays(2)] = 1 }));
        Assert.Equal(0, Cost(r, Rules.SplitWeekend));
    }

    [Fact]
    public void Closed_day_breaks_no_handoff()
    {
        var sunday = Fri5.AddDays(2);
        var p = Problem(2027, 2, noCoverage: new HashSet<(int, DateOnly)> { (10, sunday) });
        var r = Evaluator.Evaluate(p, Schedule(p, new() { [Fri5] = 1, [Fri5.AddDays(1)] = 1 }));
        Assert.Equal(0, Cost(r, Rules.WeekendHandoff));
        Assert.DoesNotContain(WeekendRules.HandoffPairs(p), x => x.To == sunday);
    }

    [Fact]
    public void Weekend_continuing_from_history_is_scored_against_the_history_provider()
    {
        // May 2027 starts on a Saturday: weekend Fri Apr 30 – Sun May 2. Alpha covered Apr 30.
        var p = Problem(2027, 5, history: [new Assignment(10, new DateOnly(2027, 4, 30), 1)]);
        var may1 = new DateOnly(2027, 5, 1);
        var may2 = new DateOnly(2027, 5, 2);

        var continued = Evaluator.Evaluate(p, Schedule(p, new() { [may1] = 1, [may2] = 1 }));
        Assert.Equal(0, Cost(continued, Rules.WeekendHandoff));

        var switched = Evaluator.Evaluate(p, Schedule(p, new() { [may1] = 2, [may2] = 2 }));
        Assert.Equal(20, Cost(switched, Rules.WeekendHandoff)); // Fri (history) → Sat
    }

    [Fact]
    public void Weekend_running_into_next_month_is_not_scored_beyond_the_month()
    {
        // April 2027 ends on Friday Apr 30; Sat/Sun are May, not scheduled yet.
        var p = Problem(2027, 4);
        Assert.DoesNotContain(WeekendRules.HandoffPairs(p), x => x.From == new DateOnly(2027, 4, 30));
    }

    [Fact]
    public void Working_consecutive_weekends_is_penalized()
    {
        var p = Problem(2027, 2);
        // Alpha works Sun Feb 7 and Fri Feb 12: back-to-back. Charlie covers every other weekend day, so
        // Charlie is back-to-back on every pair (3 pairs within February).
        var r = Evaluator.Evaluate(p, Schedule(p, new() { [Fri5.AddDays(2)] = 1, [Fri5.AddDays(7)] = 1 }));
        var alpha = r.Costs.Where(c => c.Rule == Rules.BackToBackWeekends && c.ProviderId == 1).ToList();
        Assert.Single(alpha);
        Assert.Equal(40, alpha[0].Cost);
        Assert.Equal(3, r.Costs.Count(c => c.Rule == Rules.BackToBackWeekends && c.ProviderId == 3));
    }

    [Fact]
    public void Back_to_back_counts_the_previous_weekend_from_history()
    {
        // Alpha worked Sun Jan 31 (history). Working Fri Feb 5 is back-to-back.
        var p = Problem(2027, 2, history: [new Assignment(10, new DateOnly(2027, 1, 31), 1)]);
        var r = Evaluator.Evaluate(p, Schedule(p, new() { [Fri5] = 1 }));
        Assert.Contains(r.Costs, c => c.Rule == Rules.BackToBackWeekends && c.ProviderId == 1);
    }

    [Fact]
    public void History_before_history_start_is_ignored()
    {
        var p = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(3, "Charlie", "CHA")],
            Facilities = [new(10, "North", "NOR")],
            History = [new Assignment(10, new DateOnly(2027, 1, 31), 1)],
            HistoryStartsOn = new DateOnly(2027, 2, 1),
            Weights = WeekendOnly,
        };
        var r = Evaluator.Evaluate(p, Schedule(p, new() { [Fri5] = 1 }));
        Assert.DoesNotContain(r.Costs, c => c.Rule == Rules.BackToBackWeekends && c.ProviderId == 1);
    }
}
