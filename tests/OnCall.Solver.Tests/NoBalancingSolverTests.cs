using OnCall.Domain;
using OnCall.Domain.Scoring;
using OnCall.Solver;

namespace OnCall.Solver.Tests;

/// <summary>The two-stage solve with no-balancing providers (NBTPs): placed first, then everyone else.</summary>
public class NoBalancingSolverTests
{
    private static readonly SolverOptions Options = new(TimeLimitSeconds: 20);
    private static readonly DateOnly Feb3 = new(2027, 2, 3); // a Wednesday

    /// <summary>February 2027, three balanced providers (1–3) plus the given NBTPs (ids 7, 8, …).</summary>
    private static ScheduleProblem Problem(int facilities = 2, int nbtps = 1,
        Dictionary<(int, DateOnly), int>? datePrefs = null, Dictionary<(int, int), int>? facilityPrefs = null,
        IReadOnlyList<AdHocRule>? rules = null, IReadOnlyList<Assignment>? pins = null) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = Enumerable.Range(1, 3).Select(i => new Provider(i, $"P{i}", $"P{i}"))
            .Concat(Enumerable.Range(7, nbtps).Select(i => new Provider(i, $"N{i}", $"N{i}", NoBalancing: true)))
            .ToList(),
        Facilities = Enumerable.Range(10, facilities).Select(i => new Facility(i, $"F{i}", $"F{i}")).ToList(),
        DatePreferences = datePrefs ?? [],
        FacilityPreferences = facilityPrefs ?? [],
        AdHocRules = rules ?? [],
        Pins = pins ?? [],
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

    private static List<Assignment> Of(SolveResult r, int providerId) => r.Assignments.Where(a => a.ProviderId == providerId).ToList();

    [Fact]
    public void Nbtp_with_no_affirmative_preference_is_never_assigned()
    {
        var r = SolveChecked(Problem());
        Assert.Empty(Of(r, 7));
    }

    [Fact]
    public void Nbtp_takes_every_preferred_date_and_nothing_else()
    {
        var rules = new AdHocRule[] { new DayOfWeekRule(7, new HashSet<DayOfWeek> { DayOfWeek.Monday }, DatePreference.Prefer) { Id = 1 } };
        var p = Problem(rules: rules);
        var r = SolveChecked(p);
        var mine = Of(r, 7);
        Assert.Equal(4, mine.Count); // every Monday in February 2027, at one of the facilities
        Assert.All(mine, a => Assert.Equal(DayOfWeek.Monday, a.Date.DayOfWeek));
        // Balancing shares the remaining 52 slots among the three balanced providers only.
        Assert.DoesNotContain(Evaluator.Evaluate(p, r.Assignments).Costs, c => c.ProviderId == 7 && c.Rule.StartsWith("Balance"));
    }

    [Fact]
    public void Nbtp_takes_every_day_at_a_preferred_facility_on_a_neutral_date()
    {
        var p = Problem(facilityPrefs: new() { [(7, 10)] = 4 }, datePrefs: new() { [(7, Feb3)] = DatePreference.AvoidStrongly });
        var r = SolveChecked(p);
        var mine = Of(r, 7);
        Assert.Equal(27, mine.Count); // every day at F10 except the avoided one
        Assert.All(mine, a => Assert.Equal(10, a.FacilityId));
        Assert.DoesNotContain(mine, a => a.Date == Feb3);
    }

    [Fact]
    public void Nbtp_covers_every_preferred_facility_on_the_same_day()
    {
        var p = Problem(facilityPrefs: new() { [(7, 10)] = 4, [(7, 11)] = 5 });
        var r = SolveChecked(p);
        Assert.Equal(56, Of(r, 7).Count); // both facilities, all 28 days
    }

    [Fact]
    public void A_preferred_date_adds_one_facility_beside_the_preferred_ones()
    {
        // Prefers F10 every day and Mondays: on a Monday, F10 plus one of F11 and F12.
        var mondays = new AdHocRule[] { new DayOfWeekRule(7, new HashSet<DayOfWeek> { DayOfWeek.Monday }, DatePreference.Prefer) { Id = 1 } };
        var p = Problem(facilities: 3, facilityPrefs: new() { [(7, 10)] = 4 }, rules: mondays);
        var mine = Of(SolveChecked(p), 7);
        Assert.Equal(28 + 4, mine.Count);
        Assert.All(mine.GroupBy(a => a.Date), g => Assert.Equal(g.Key.DayOfWeek == DayOfWeek.Monday ? 2 : 1, g.Count()));
    }

    [Fact]
    public void Pins_may_put_an_nbtp_on_several_facilities_a_day()
    {
        var p = Problem(facilities: 3, pins: [new Assignment(10, Feb3, 7), new Assignment(11, Feb3, 7)]);
        var mine = Of(SolveChecked(p), 7);
        Assert.Equal([10, 11], mine.Select(a => a.FacilityId).Order());
    }

    [Fact]
    public void Monthly_limit_counts_days_not_facilities()
    {
        var p = Problem(facilityPrefs: new() { [(7, 10)] = 4, [(7, 11)] = 4 },
            rules: [new MonthlyLimitRule(7, null, 10, RuleStrength.Hard) { Id = 1 }]);
        var mine = Of(SolveChecked(p), 7);
        Assert.Equal(10, mine.Select(a => a.Date).Distinct().Count());
        Assert.Equal(20, mine.Count);
    }

    [Fact]
    public void Nbtps_have_no_weekend_handoff_or_back_to_back_costs()
    {
        // Every weekend at F10 is the NBTP's on Fridays only: handoffs Fri → Sat and back-to-back weekends galore.
        var fridays = new AdHocRule[] { new DayOfWeekRule(7, new HashSet<DayOfWeek> { DayOfWeek.Friday }, DatePreference.Prefer) { Id = 1 } };
        var p = Problem(facilities: 1, rules: fridays);
        var r = SolveChecked(p);
        Assert.Equal(4, Of(r, 7).Count);
        var costs = Evaluator.Evaluate(p, r.Assignments).Costs;
        Assert.DoesNotContain(costs, c => c.Rule == Rules.BackToBackWeekends && c.ProviderId == 7);
        Assert.DoesNotContain(costs, c => c.Rule == Rules.WeekendHandoff && c.Description.Contains("N7"));
    }

    [Fact]
    public void Placing_nbtps_never_breaks_a_hard_rule_for_others()
    {
        // One facility. The NBTP prefers Feb 3, but P1 must work that day: P1 gets it.
        var p = Problem(facilities: 1, datePrefs: new() { [(7, Feb3)] = DatePreference.PreferStrongly, [(1, Feb3)] = DatePreference.Must });
        var r = SolveChecked(p);
        Assert.Contains(r.Assignments, a => a.ProviderId == 1 && a.Date == Feb3);
        Assert.Empty(Of(r, 7));
    }

    [Fact]
    public void Stronger_preference_wins_between_nbtps()
    {
        var p = Problem(facilities: 1, nbtps: 2,
            datePrefs: new() { [(7, Feb3)] = DatePreference.Prefer, [(8, Feb3)] = DatePreference.PreferStrongly });
        var r = SolveChecked(p);
        Assert.Contains(r.Assignments, a => a.ProviderId == 8 && a.Date == Feb3);
    }

    [Fact]
    public void Mild_consecutive_limit_is_hard_for_an_nbtp()
    {
        var p = Problem(facilityPrefs: new() { [(7, 10)] = 5 }, rules: [new ConsecutiveDaysRule(null, 3, RuleStrength.Mild) { Id = 1 }]);
        var r = SolveChecked(p);
        var days = Of(r, 7).Select(a => a.Date).ToHashSet();
        Assert.Equal(21, days.Count); // 3 on, 1 off across 28 days
        Assert.DoesNotContain(p.Days, d => Enumerable.Range(0, 4).All(i => days.Contains(d.AddDays(i))));
    }

    [Fact]
    public void A_pin_lets_an_nbtp_cover_a_slot_they_did_not_prefer()
    {
        // Feb 3 is neutral; Feb 4 is a date they asked to avoid. Pinned (a hand edit pins), both are allowed.
        var p = Problem(datePrefs: new() { [(7, Feb3.AddDays(1))] = DatePreference.Avoid },
            pins: [new Assignment(10, Feb3, 7), new Assignment(11, Feb3.AddDays(1), 7)]);
        var r = SolveChecked(p);
        Assert.Equal([Feb3, Feb3.AddDays(1)], Of(r, 7).Select(a => a.Date).Order());
    }

    [Fact]
    public void Pinning_an_nbtp_to_a_disliked_facility_is_explained()
    {
        var p = Problem(facilityPrefs: new() { [(7, 10)] = 2 }, pins: [new Assignment(10, Feb3, 7)]);
        var result = CpSatScheduler.Solve(p, Options);
        Assert.Equal(SolveStatus.Infeasible, result.Status);
        var items = Assert.Single(result.Conflicts).Items;
        Assert.Contains(items, i => i.Kind == ConflictKind.NoBalancing && i.ProviderId == 7);
        Assert.Contains(items, i => i.Kind == ConflictKind.Pinned);
    }
}
