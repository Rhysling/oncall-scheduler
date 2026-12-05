using OnCall.Domain;
using OnCall.Domain.Scoring;

namespace OnCall.Domain.Tests;

public class EvaluatorTests
{
    // February 2027: 28 days. Two providers, one facility.
    private static readonly DateOnly Feb1 = new(2027, 2, 1);

    /// <summary>These tests cover preferences and hard rules; balancing and weekends have their own tests.</summary>
    internal static readonly ScoringWeights PreferencesOnly =
        new(BalanceTotalMonth: 0, BalanceTotalRolling: 0, BalanceWeekendRolling: 0, BalanceHolidayRolling: 0,
            WeekendHandoff: 0, BackToBackWeekends: 0);

    private static ScheduleProblem Problem(
        Dictionary<(int, DateOnly), int>? datePrefs = null,
        Dictionary<(int, int), int>? facilityPrefs = null,
        HashSet<(int, DateOnly)>? noCoverage = null) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA")],
        Facilities = [new(10, "North", "NOR")],
        DatePreferences = datePrefs ?? [],
        FacilityPreferences = facilityPrefs ?? [],
        NoCoverageNeeded = noCoverage ?? [],
        Weights = PreferencesOnly,
    };

    /// <summary>Provider 1 every day except where overridden.</summary>
    private static List<Assignment> AllAlpha(ScheduleProblem p, Dictionary<DateOnly, int>? overrides = null) =>
        p.Days.Select(d => new Assignment(10, d, overrides?.GetValueOrDefault(d, 1) ?? 1)).ToList();

    private static IEnumerable<string> RulesOf(EvaluationResult r) => r.Violations.Select(v => v.Rule);

    [Fact]
    public void Complete_schedule_with_default_preferences_costs_nothing()
    {
        var p = Problem();
        var r = Evaluator.Evaluate(p, AllAlpha(p));
        Assert.True(r.IsFeasible);
        Assert.Equal(0, r.TotalCost);
    }

    [Fact]
    public void Empty_schedule_reports_every_facility_day_uncovered()
    {
        var p = Problem();
        var r = Evaluator.Evaluate(p, []);
        Assert.Equal(28, r.Violations.Count(v => v.Rule == Rules.Uncovered));
    }

    [Fact]
    public void Facility_day_not_needing_coverage_is_not_uncovered_and_must_stay_empty()
    {
        var p = Problem(noCoverage: [(10, Feb1)]);
        var withoutFeb1 = AllAlpha(p).Where(a => a.Date != Feb1).ToList();
        Assert.True(Evaluator.Evaluate(p, withoutFeb1).IsFeasible);
        Assert.Contains(Rules.CoverageNotNeeded, RulesOf(Evaluator.Evaluate(p, AllAlpha(p))));
    }

    [Fact]
    public void Detects_double_coverage_and_double_booking()
    {
        var p = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA")],
            Facilities = [new(10, "North", "NOR"), new(11, "South", "SOU")],
            Weights = PreferencesOnly,
        };
        var schedule = p.Days.SelectMany(d => new[] { new Assignment(10, d, 1), new Assignment(11, d, 2) }).ToList();
        schedule.Add(new Assignment(10, Feb1, 2)); // Bravo also at North on Feb 1 → North double covered, Bravo double booked
        var rules = RulesOf(Evaluator.Evaluate(p, schedule)).ToList();
        Assert.Contains(Rules.DoubleCovered, rules);
        Assert.Contains(Rules.ProviderDoubleBooked, rules);
    }

    [Fact]
    public void Detects_forbidden_date_missed_must_date_and_cannot_facility()
    {
        var p = Problem(
            datePrefs: new() { [(1, Feb1)] = DatePreference.Forbidden, [(2, Feb1.AddDays(1))] = DatePreference.Must },
            facilityPrefs: new() { [(1, 10)] = FacilityPreference.Cannot });
        var rules = RulesOf(Evaluator.Evaluate(p, AllAlpha(p))).ToList();
        Assert.Contains(Rules.ForbiddenDate, rules);
        Assert.Contains(Rules.MustDateMissed, rules);
        Assert.Contains(Rules.CannotFacility, rules);
    }

    [Fact]
    public void Reports_assignments_outside_the_month_or_for_unknown_ids()
    {
        var p = Problem();
        var schedule = AllAlpha(p);
        schedule.Add(new Assignment(10, new DateOnly(2027, 3, 1), 1));
        schedule.Add(new Assignment(99, Feb1, 1));
        Assert.Equal(2, Evaluator.Evaluate(p, schedule).Violations.Count(v => v.Rule == Rules.InvalidAssignment));
    }

    [Fact]
    public void Soft_costs_follow_the_weights()
    {
        // Weights: date 10, facility 3.
        var p = Problem(
            datePrefs: new()
            {
                [(1, Feb1)] = DatePreference.AvoidStrongly,           // Alpha works it → 2 × 10 = 20
                [(2, Feb1.AddDays(1))] = DatePreference.Prefer,       // Bravo doesn't get it → 1 × 10 = 10
            },
            facilityPrefs: new() { [(1, 10)] = 1, [(2, 10)] = 5 }); // Alpha at pref 1 → (3 − 1) × 3 = 6 per day

        var r = Evaluator.Evaluate(p, AllAlpha(p));
        Assert.True(r.IsFeasible);
        Assert.Equal(20, r.CostByRule[Rules.AvoidedDate]);
        Assert.Equal(10, r.CostByRule[Rules.MissedPreferredDate]);
        Assert.Equal(28 * 6, r.CostByRule[Rules.FacilityPreference]);
        Assert.Equal(20 + 10 + 28 * 6, r.TotalCost);
    }

    [Fact]
    public void Facility_preferences_are_scored_from_the_default()
    {
        // Weight 3: pref 3 → 0, pref 5 → (3 − 5) × 3 = −6 per day (a credit), pref 2 → +3 per day.
        Assert.Equal(0, Evaluator.Evaluate(Problem(facilityPrefs: new() { [(1, 10)] = 3 }), AllAlpha(Problem())).TotalCost);

        var top = Problem(facilityPrefs: new() { [(1, 10)] = 5 });
        var r = Evaluator.Evaluate(top, AllAlpha(top));
        Assert.Equal(-28 * 6, r.CostByRule[Rules.FacilityPreference]);
        Assert.All(r.Costs, c => Assert.Equal(-6, c.Cost));

        var low = Problem(facilityPrefs: new() { [(1, 10)] = 2 });
        Assert.Equal(28 * 3, Evaluator.Evaluate(low, AllAlpha(low)).TotalCost);
    }

    [Fact]
    public void Validate_rejects_out_of_range_preferences()
    {
        var p = Problem(datePrefs: new() { [(1, Feb1)] = 7 }, facilityPrefs: new() { [(1, 10)] = -1 });
        Assert.Equal(2, p.Validate().Count);
    }
}
