using OnCall.Domain;
using OnCall.Domain.Scoring;

namespace OnCall.Domain.Tests;

/// <summary>No-balancing providers (NBTPs): which slots they may cover, and how balancing leaves them out.</summary>
public class NoBalancingTests
{
    // February 2027: Mon Feb 1 … Sun Feb 28.
    private static readonly DateOnly Feb1 = new(2027, 2, 1);
    private const int Nbtp = 3;

    private static ScheduleProblem Problem(
        Dictionary<(int, DateOnly), int>? datePrefs = null,
        Dictionary<(int, int), int>? facilityPrefs = null,
        IReadOnlyList<Assignment>? history = null,
        IReadOnlyList<AdHocRule>? rules = null) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(Nbtp, "Nolan", "NOL", NoBalancing: true)],
        Facilities = [new(10, "North", "NOR")],
        DatePreferences = datePrefs ?? [],
        FacilityPreferences = facilityPrefs ?? [],
        History = history ?? [],
        HistoryStartsOn = history is null ? null : Feb1.AddMonths(-2),
        AdHocRules = rules ?? [],
    };

    [Theory]
    [InlineData(0, 3, false)]  // neutral date, default facility: nothing affirmative
    [InlineData(1, 3, true)]   // preferred date
    [InlineData(3, 3, true)]   // Must
    [InlineData(0, 4, true)]   // preferred facility
    [InlineData(-1, 5, false)] // preferred facility, but the date is to be avoided
    [InlineData(2, 2, false)]  // preferred date, but a disliked facility
    [InlineData(2, 0, false)]  // Cannot
    public void Affirmative_needs_one_positive_and_no_negative(int datePref, int facilityPref, bool expected)
    {
        var p = Problem(new() { [(Nbtp, Feb1)] = datePref }, new() { [(Nbtp, 10)] = facilityPref });
        Assert.Equal(expected, p.IsAffirmative(Nbtp, 10, Feb1));
        Assert.Equal(expected, p.IsEligible(Nbtp, 10, Feb1));
    }

    [Fact]
    public void Strength_adds_date_and_facility_parts()
    {
        var p = Problem(new() { [(Nbtp, Feb1)] = DatePreference.Must }, new() { [(Nbtp, 10)] = FacilityPreference.Highest });
        Assert.Equal(4, p.AffirmativeStrength(Nbtp, 10, Feb1)); // Must counts like Prefer strongly (2), plus 5 − 3
    }

    [Fact]
    public void Weekly_rule_makes_dates_affirmative()
    {
        var p = Problem(rules: [new DayOfWeekRule(Nbtp, new HashSet<DayOfWeek> { DayOfWeek.Monday }, DatePreference.Prefer) { Id = 1 }]);
        Assert.True(p.IsEligible(Nbtp, 10, Feb1));             // a Monday
        Assert.False(p.IsEligible(Nbtp, 10, Feb1.AddDays(1))); // a Tuesday
    }

    [Fact]
    public void Balanced_providers_are_unaffected()
    {
        var p = Problem();
        Assert.True(p.IsEligible(1, 10, Feb1));
        Assert.False(p.IsNoBalancing(1));
        Assert.True(p.IsNoBalancing(Nbtp));
    }

    [Fact]
    public void Balancing_leaves_out_the_nbtp_and_the_slots_they_cover()
    {
        var p = Problem();
        var rule = Balancing.ActiveRules(p).Single(r => r.Name == Rules.BalanceTotalMonth);
        // The NBTP covers the four Mondays; Alpha and Bravo share the other 24 days.
        var schedule = p.Days.Select(d => new Assignment(10, d, d.DayOfWeek == DayOfWeek.Monday ? Nbtp : d.Day % 2 == 0 ? 1 : 2)).ToList();

        var targets = Balancing.Targets(p, rule, schedule);
        Assert.Equal([1, 2], targets.Select(t => t.ProviderId).Order());
        Assert.All(targets, t => Assert.Equal(120, t.TargetTenths));

        var rows = Balancing.Measure(p, rule, schedule);
        Assert.All(rows, r => Assert.Equal(0, r.DeviationTenths));
        Assert.DoesNotContain(Evaluator.Evaluate(p, schedule).Costs, c => c.ProviderId == Nbtp && c.Rule.StartsWith("Balance"));
    }

    [Fact]
    public void Nbtp_history_is_not_counted()
    {
        // In January the NBTP covered every day; balanced providers have no history to share.
        var jan = Enumerable.Range(0, 31).Select(i => new Assignment(10, Feb1.AddMonths(-1).AddDays(i), Nbtp)).ToList();
        var p = Problem(history: jan);
        var rule = Balancing.ActiveRules(p).Single(r => r.Name == Rules.BalanceTotalRolling);
        var targets = Balancing.Targets(p, rule, []);
        Assert.All(targets, t => Assert.Equal(0, t.HistoryCount));
        Assert.All(targets, t => Assert.Equal(140, t.TargetTenths)); // only February's 28 days, split two ways
    }

    [Fact]
    public void Evaluator_reports_an_nbtp_on_a_slot_without_affirmative_preference()
    {
        var p = Problem(new() { [(Nbtp, Feb1.AddDays(1))] = DatePreference.Avoid });
        var schedule = p.Days.Select(d => new Assignment(10, d, d.Day <= 2 ? Nbtp : 1)).ToList();
        var violations = Evaluator.Evaluate(p, schedule).Violations.Where(v => v.Rule == Rules.NoBalancingSlot).ToList();
        Assert.Equal(2, violations.Count);
        Assert.Contains("neither", violations[0].Description);
        Assert.Contains("negative", violations[1].Description);
    }

    [Theory]
    [InlineData(0, 3, true)]   // neutral slot
    [InlineData(-2, 3, true)]  // a date they asked to avoid: any date is fine when placed by hand
    [InlineData(0, 2, false)]  // but not a disliked facility
    [InlineData(-3, 3, false)] // and a Forbidden date stays a hard rule for everyone
    public void A_pin_allows_any_date_at_a_facility_that_is_not_disliked(int datePref, int facilityPref, bool expected)
    {
        var p = Problem(new() { [(Nbtp, Feb1)] = datePref }, new() { [(Nbtp, 10)] = facilityPref })
            .WithPins([new Assignment(10, Feb1, Nbtp)]);
        Assert.Equal(expected, p.IsEligible(Nbtp, 10, Feb1));
        Assert.False(p.IsEligible(Nbtp, 10, Feb1.AddDays(1))); // the pin is for that one slot
    }

    [Fact]
    public void Evaluator_accepts_a_pinned_nbtp_slot()
    {
        var p = Problem(new() { [(Nbtp, Feb1)] = DatePreference.Avoid });
        var schedule = p.Days.Select(d => new Assignment(10, d, d == Feb1 ? Nbtp : 1)).ToList();
        Assert.Contains(Evaluator.Evaluate(p, schedule).Violations, v => v.Rule == Rules.NoBalancingSlot);
        var pinned = p.WithPins([new Assignment(10, Feb1, Nbtp)]);
        Assert.DoesNotContain(Evaluator.Evaluate(pinned, schedule).Violations, v => v.Rule == Rules.NoBalancingSlot);
    }

    [Fact]
    public void Nbtp_consecutive_and_monthly_maximum_become_hard()
    {
        var p = Problem(rules:
        [
            new ConsecutiveDaysRule(null, 3, RuleStrength.Mild) { Id = 1 },
            new MonthlyLimitRule(Nbtp, 2, 8, RuleStrength.Strong) { Id = 2 },
        ]);
        var checks = AdHocChecks.For(p);
        Assert.All(checks.OfType<ConsecutiveCheck>().Where(c => c.ProviderId == Nbtp), c => Assert.Equal(RuleStrength.Hard, c.Strength));
        Assert.All(checks.OfType<ConsecutiveCheck>().Where(c => c.ProviderId != Nbtp), c => Assert.Equal(RuleStrength.Mild, c.Strength));

        var monthly = checks.OfType<MonthlyCountCheck>().ToList();
        Assert.Equal(2, monthly.Count);
        Assert.Contains(monthly, c => c.Strength == RuleStrength.Hard && c.Limit is { MaxDays: 8, MinDays: null });
        Assert.Contains(monthly, c => c.Strength == RuleStrength.Strong && c.Limit is { MinDays: 2, MaxDays: null });
    }

    [Fact]
    public void Keep_apart_between_two_nbtps_becomes_hard()
    {
        var p = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Nolan", "NOL", true), new(3, "Ngozi", "NGO", true)],
            Facilities = [new(10, "North", "NOR")],
            AdHocRules = [new KeepApartRule(2, 3, RuleStrength.Mild) { Id = 1 }, new KeepApartRule(1, 2, RuleStrength.Mild) { Id = 2 }],
        };
        var checks = AdHocChecks.For(p).OfType<BothWorkCheck>().ToList();
        Assert.All(checks.Where(c => c.Rule.Id == 1), c => Assert.Equal(RuleStrength.Hard, c.Strength));
        Assert.All(checks.Where(c => c.Rule.Id == 2), c => Assert.Equal(RuleStrength.Mild, c.Strength));
    }
}

/// <summary>The one-facility-a-day rule, and how a no-balancing provider may cover more.</summary>
public class OneFacilityADayTests
{
    private static readonly DateOnly Feb1 = new(2027, 2, 1);
    private const int Nbtp = 3;

    /// <summary>February 2027, three facilities (10–12); the NBTP prefers North (10) and has the given South preference.</summary>
    private static ScheduleProblem Problem(int southPref = FacilityPreference.Default, IReadOnlyList<Assignment>? pins = null) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(Nbtp, "Nolan", "NOL", NoBalancing: true)],
        Facilities = [new(10, "North", "NOR"), new(11, "South", "SOU"), new(12, "East", "EAS")],
        FacilityPreferences = new Dictionary<(int, int), int> { [(Nbtp, 10)] = 4, [(Nbtp, 11)] = southPref, [(1, 10)] = 4 },
        Pins = pins ?? [],
    };

    [Theory]
    [InlineData(1, new[] { 10, 11 }, true)]           // a balanced provider: one facility, even a preferred one
    [InlineData(Nbtp, new[] { 10, 11 }, false)]       // NBTP: North is preferred, so South is their one facility
    [InlineData(Nbtp, new[] { 10, 11, 12 }, true)]    // but not South and East
    [InlineData(Nbtp, new[] { 11 }, false)]
    public void Overbooked(int providerId, int[] facilities, bool expected) =>
        Assert.Equal(expected, Problem().IsOverbooked(providerId, Feb1, facilities));

    [Fact]
    public void Nbtp_may_cover_every_preferred_facility()
    {
        Assert.False(Problem(southPref: 5).IsOverbooked(Nbtp, Feb1, [10, 11, 12]));
    }

    [Fact]
    public void Pinned_slots_may_exceed_one_facility_but_not_with_an_unpinned_one()
    {
        var both = Problem(pins: [new Assignment(11, Feb1, Nbtp), new Assignment(12, Feb1, Nbtp)]);
        Assert.False(both.IsOverbooked(Nbtp, Feb1, [10, 11, 12]));
        var one = Problem(pins: [new Assignment(11, Feb1, Nbtp)]);
        Assert.True(one.IsOverbooked(Nbtp, Feb1, [11, 12]));
        var balanced = Problem(pins: [new Assignment(11, Feb1, 1), new Assignment(12, Feb1, 1)]);
        Assert.True(balanced.IsOverbooked(1, Feb1, [11, 12])); // pins don't exempt a balanced provider
    }

    [Fact]
    public void Evaluator_reports_double_booking_by_the_same_rule()
    {
        var p = Problem();
        var nbtpTwo = new[] { new Assignment(10, Feb1, Nbtp), new Assignment(11, Feb1, Nbtp) };
        Assert.DoesNotContain(Evaluator.Evaluate(p, nbtpTwo).Violations, v => v.Rule == Rules.ProviderDoubleBooked);
        var nbtpThree = nbtpTwo.Append(new Assignment(12, Feb1, Nbtp)).ToList();
        Assert.Contains(Evaluator.Evaluate(p, nbtpThree).Violations, v => v.Rule == Rules.ProviderDoubleBooked && v.Description.Contains("no balancing"));
        var balanced = new[] { new Assignment(10, Feb1, 1), new Assignment(11, Feb1, 1) };
        Assert.Contains(Evaluator.Evaluate(p, balanced).Violations, v => v.Rule == Rules.ProviderDoubleBooked);
    }
}
