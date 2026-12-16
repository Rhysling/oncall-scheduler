using OnCall.Domain;
using OnCall.Domain.Scoring;

namespace OnCall.Domain.Tests;

/// <summary>
/// A weekend-covered facility (W) covered on weekends with F, whose linked facility is L, and with fallback B: which
/// pairing applies, and how the Evaluator, balancing and the link checks treat it.
/// </summary>
public class WeekendCoveredWithTests
{
    private const int F = 10, L = 11, W = 12, B = 13, Nbtp = 7, Nbtp2 = 8;
    private static readonly DateOnly Fri = new(2027, 2, 5), Sat = new(2027, 2, 6), Mon = new(2027, 2, 8);

    private static ScheduleProblem Problem(IReadOnlySet<(int, DateOnly)>? noCoverage = null,
        Dictionary<(int, int), int>? facilityPrefs = null) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(3, "Charlie", "CHA"), new(4, "Delta", "DEL"),
            new(Nbtp, "Nolan", "NOL", NoBalancing: true), new(Nbtp2, "Nora", "NOR", NoBalancing: true)],
        Facilities = [new(F, "With", "WTH"), new(L, "Linked", "LNK", CoveredWithId: F),
            new(W, "Weekend", "WKD", WeekendWithId: F, WeekendFallbackId: B), new(B, "Fallback", "FBK")],
        NoCoverageNeeded = noCoverage ?? new HashSet<(int, DateOnly)>(),
        // The no-balancing providers may cover anything (facility preference 4 everywhere) except as overridden.
        FacilityPreferences = facilityPrefs ?? new Dictionary<(int, int), int>
        {
            [(Nbtp, F)] = 4, [(Nbtp, L)] = 4, [(Nbtp, W)] = 4, [(Nbtp, B)] = 4,
            [(Nbtp2, F)] = 4, [(Nbtp2, L)] = 4, [(Nbtp2, W)] = 4, [(Nbtp2, B)] = 4,
        },
    };

    private static WeekendCover Cover(ScheduleProblem p, DateOnly d, Dictionary<int, int> noBalancing) =>
        p.WeekendCoverOn(W, d, f => noBalancing.TryGetValue(f, out var q) ? q : null);

    [Fact]
    public void Own_provider_when_the_with_facility_provider_covers_its_linked_facility()
    {
        var p = Problem();
        Assert.Equal(WeekendCover.Own, Cover(p, Fri, []));
        Assert.Equal(WeekendCover.Own, Cover(p, Fri, new() { [F] = Nbtp })); // the no-balancing provider at F covers L too
    }

    [Fact]
    public void Paired_with_the_with_facility_when_a_no_balancing_provider_covers_its_linked_facility()
    {
        var p = Problem();
        Assert.Equal(WeekendCover.With, Cover(p, Fri, new() { [L] = Nbtp }));
        Assert.Equal(WeekendCover.With, Cover(p, Sat, new() { [L] = Nbtp, [F] = Nbtp2 })); // Nora may cover W
        Assert.Equal(WeekendCover.Own, Cover(p, Mon, new() { [L] = Nbtp })); // weekdays: no pairing
    }

    [Fact]
    public void A_no_balancing_provider_at_W_releases_the_pairing()
    {
        Assert.Equal(WeekendCover.Own, Cover(Problem(), Fri, new() { [L] = Nbtp, [W] = Nbtp2 }));
    }

    [Fact]
    public void With_facility_closed_with_its_linked_facility_closed_too_pairs_with_the_with_facility()
    {
        var closedL = new HashSet<(int, DateOnly)> { (L, Fri) };
        Assert.Equal(WeekendCover.With, Cover(Problem(closedL), Fri, []));
    }

    [Fact]
    public void Fallback_when_the_with_facility_is_closed_or_its_provider_may_not_cover_W()
    {
        var closed = new HashSet<(int, DateOnly)> { (F, Fri) };
        Assert.Equal(WeekendCover.Fallback, Cover(Problem(closed), Fri, new() { [L] = Nbtp }));

        // Nora at F is not allowed at W; Nolan covers L.
        var prefs = new Dictionary<(int, int), int> { [(Nbtp, L)] = 4, [(Nbtp2, F)] = 4, [(Nbtp2, W)] = FacilityPreference.Cannot };
        Assert.Equal(WeekendCover.Fallback, Cover(Problem(facilityPrefs: prefs), Fri, new() { [L] = Nbtp, [F] = Nbtp2 }));

        // ...and the fallback closed too: W has its own provider.
        var bothClosed = new HashSet<(int, DateOnly)> { (F, Fri), (B, Fri) };
        Assert.Equal(WeekendCover.Own, Cover(Problem(bothClosed), Fri, new() { [L] = Nbtp }));
    }

    /// <summary>Every slot filled: Alpha at F and L, Bravo at W, Charlie at B, except as overridden.</summary>
    private static List<Assignment> Schedule(ScheduleProblem p, params Assignment[] overrides) =>
        p.Days.SelectMany(d => new[] { new Assignment(F, d, 1), new Assignment(L, d, 1), new Assignment(W, d, 2), new Assignment(B, d, 3) })
            .Where(a => p.RequiresCoverage(a.FacilityId, a.Date))
            .Where(a => !overrides.Any(o => o.FacilityId == a.FacilityId && o.Date == a.Date))
            .Concat(overrides.Where(o => o.ProviderId != 0))
            .ToList();

    private static List<string> RulesBroken(ScheduleProblem p, List<Assignment> s) =>
        Evaluator.Evaluate(p, s).Violations.Select(v => v.Rule).ToList();

    [Fact]
    public void Evaluator_requires_the_with_facility_provider_on_a_paired_day()
    {
        var p = Problem();
        Assert.Empty(RulesBroken(p, Schedule(p)));
        Assert.Equal([Rules.WeekendCoveredWith], RulesBroken(p, Schedule(p, new Assignment(L, Fri, Nbtp))));
        Assert.Empty(RulesBroken(p, Schedule(p, new Assignment(L, Fri, Nbtp), new Assignment(W, Fri, 1))));
        // On a weekday, Alpha at F and W is double booking.
        Assert.Contains(Rules.ProviderDoubleBooked, RulesBroken(p, Schedule(p, new Assignment(L, Mon, Nbtp), new Assignment(W, Mon, 1))));
    }

    [Fact]
    public void Evaluator_requires_the_fallback_provider_when_the_with_facility_is_closed()
    {
        var p = Problem(new HashSet<(int, DateOnly)> { (F, Sat) });
        var s = Schedule(p, new Assignment(L, Sat, Nbtp));
        Assert.Equal([Rules.WeekendCoveredWith], RulesBroken(p, s));
        Assert.Empty(RulesBroken(p, Schedule(p, new Assignment(L, Sat, Nbtp), new Assignment(W, Sat, 3))));
    }

    [Fact]
    public void Evaluator_rejects_a_balanced_pairing_on_a_day_W_needs_its_own_provider()
    {
        var p = Problem();
        Assert.Equal([Rules.WeekendCoveredWith], RulesBroken(p, Schedule(p, new Assignment(W, Fri, 3)))); // Charlie at B and W
        Assert.Contains(Rules.ProviderDoubleBooked, RulesBroken(p, Schedule(p, new Assignment(W, Fri, 1)))); // Alpha at F, L and W
    }

    [Fact]
    public void A_paired_day_counts_once_and_W_on_its_own_counts_as_a_day()
    {
        var p = Problem();
        var rule = Balancing.ActiveRules(p).Single(r => r.Name == Rules.BalanceTotalMonth);
        var unpaired = Schedule(p);
        var paired = Schedule(p, new Assignment(L, Fri, Nbtp), new Assignment(W, Fri, 1));

        // 28 days × 3 counted facilities (F, W, B) = 84; on the paired Friday W doesn't count, and Nolan's L doesn't either.
        int Total(List<Assignment> s) => Balancing.Targets(p, rule, s).Sum(t => t.TargetTenths);
        Assert.InRange(Total(unpaired), 838, 842); // shares are rounded per provider
        Assert.InRange(Total(paired), 828, 832);
        Assert.Equal(28, Balancing.Measure(p, rule, paired).Single(r => r.ProviderId == 1).Count); // F every day; W on Friday is no extra day
        Assert.Equal(27, Balancing.Measure(p, rule, paired).Single(r => r.ProviderId == 2).Count);
    }

    [Fact]
    public void W_has_no_weekend_handoffs()
    {
        var p = Problem();
        Assert.DoesNotContain(WeekendRules.HandoffPairs(p), x => x.FacilityId == W);
        Assert.DoesNotContain(WeekendRules.SplitTriples(p), x => x.FacilityId == W);
        Assert.Contains(WeekendRules.HandoffPairs(p), x => x.FacilityId == B);
    }

    [Fact]
    public void One_day_of_work_allows_W_with_a_partner_on_weekends_only()
    {
        var p = Problem();
        Assert.True(p.IsOneDayOfWork([F, W], Fri));
        Assert.True(p.IsOneDayOfWork([B, W], Sat));
        Assert.False(p.IsOneDayOfWork([F, W], Mon));
        Assert.False(p.IsOneDayOfWork([F, L, W], Fri));
        Assert.False(p.IsOneDayOfWork([L, W], Fri));
        Assert.False(p.CountsAsOwnDay(W, Fri, [F, W]));
        Assert.True(p.CountsAsOwnDay(W, Mon, [W]));
    }

    private static FacilityLinks Links(int id, int? coveredWith = null, int? with = null, int? fallback = null) =>
        new(id, $"F{id}", coveredWith, with, fallback);

    [Fact]
    public void Link_checks_accept_the_intended_setup()
    {
        Assert.Empty(ScheduleProblem.LinkProblems([Links(F), Links(L, coveredWith: F), Links(W, with: F, fallback: B), Links(B)]));
        Assert.Empty(Problem().Validate());
    }

    [Theory]
    [InlineData("needs a facility")]
    [InlineData("can't be itself")]
    [InlineData("unknown facility")]
    [InlineData("different facility")]
    [InlineData("every day")]
    [InlineData("is covered with it")]
    [InlineData("itself covered with")]
    [InlineData("has F11 covered with it")]
    [InlineData("only one level")]
    [InlineData("named by only one")]
    public void Link_checks_reject_setups_that_could_give_a_provider_three_facilities(string expected)
    {
        IReadOnlyList<FacilityLinks> all = expected switch
        {
            "needs a facility" => [Links(W, fallback: B), Links(B)],
            "can't be itself" => [Links(W, with: W)],
            "unknown facility" => [Links(W, with: 99)],
            "different facility" => [Links(F), Links(W, with: F, fallback: F)],
            "every day" => [Links(F), Links(B), Links(W, coveredWith: B, with: F)],
            "is covered with it" => [Links(F), Links(W, with: F), Links(L, coveredWith: W)],
            "itself covered with" => [Links(F, coveredWith: B), Links(B), Links(W, with: F)],
            "has F11 covered with it" => [Links(F), Links(B), Links(L, coveredWith: B), Links(W, with: F, fallback: B)],
            "only one level" => [Links(F, with: B), Links(B), Links(W, with: F)],
            "named by only one" => [Links(F), Links(W, with: F), Links(20, with: F)],
            _ => throw new ArgumentOutOfRangeException(nameof(expected)),
        };
        Assert.Contains(ScheduleProblem.LinkProblems(all), m => m.Contains(expected));
    }
}
