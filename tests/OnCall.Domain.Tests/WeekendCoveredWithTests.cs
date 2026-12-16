using OnCall.Domain;
using OnCall.Domain.Scoring;

namespace OnCall.Domain.Tests;

/// <summary>
/// A weekend-covered facility W (SLH) covered on weekends with F (AH), which has L (SEO) covered with it every day,
/// and with fallback B (MBMC): which pairing applies, and how the Evaluator, balancing and the link checks treat it.
/// When a no-balancing provider covers L, F's provider covers F alone and takes W too; otherwise B's provider does.
/// </summary>
public class WeekendCoveredWithTests
{
    private const int F = 10, L = 11, W = 12, B = 13, Nbtp = 7, Nbtp2 = 8;
    private static readonly DateOnly Fri = new(2027, 2, 5), Sat = new(2027, 2, 6), Mon = new(2027, 2, 8);

    private static Dictionary<(int, int), int> NbtpAnywhere(params (int, int, int)[] extra)
    {
        // The no-balancing providers may cover anything (facility preference 4 everywhere) except as overridden.
        var prefs = new Dictionary<(int, int), int>();
        foreach (var q in new[] { Nbtp, Nbtp2 })
        foreach (var f in new[] { F, L, W, B })
            prefs[(q, f)] = 4;
        foreach (var (p, f, v) in extra) prefs[(p, f)] = v;
        return prefs;
    }

    private static ScheduleProblem Problem(IReadOnlySet<(int, DateOnly)>? noCoverage = null,
        Dictionary<(int, int), int>? facilityPrefs = null, Dictionary<(int, DateOnly), int>? datePrefs = null) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(3, "Charlie", "CHA"), new(4, "Delta", "DEL"),
            new(Nbtp, "Nolan", "NOL", NoBalancing: true), new(Nbtp2, "Nora", "NOR", NoBalancing: true)],
        Facilities = [new(F, "With", "WTH"), new(L, "Linked", "LNK", CoveredWithId: F),
            new(W, "Weekend", "WKD", WeekendWithId: F, WeekendFallbackId: B), new(B, "Fallback", "FBK")],
        NoCoverageNeeded = noCoverage ?? new HashSet<(int, DateOnly)>(),
        FacilityPreferences = facilityPrefs ?? NbtpAnywhere(),
        DatePreferences = datePrefs ?? [],
    };

    private static WeekendCover Cover(ScheduleProblem p, DateOnly d, Dictionary<int, int> noBalancing,
        Dictionary<int, int>? everyone = null) =>
        p.WeekendCoverOn(W, d, f => noBalancing.TryGetValue(f, out var q) ? q : null,
            everyone is null ? null : f => everyone.TryGetValue(f, out var q) ? q : null);

    [Fact]
    public void Fallback_when_the_with_facility_provider_also_covers_its_linked_facility()
    {
        var p = Problem();
        Assert.Equal(WeekendCover.Fallback, Cover(p, Fri, [])); // the usual weekend: one balanced provider at F and L
        Assert.Equal(WeekendCover.Fallback, Cover(p, Fri, new() { [F] = Nbtp })); // Nolan at F covers L too
        Assert.Equal(WeekendCover.Own, Cover(p, Mon, [])); // weekdays: no pairing
    }

    [Fact]
    public void Paired_with_the_with_facility_when_a_no_balancing_provider_covers_its_linked_facility()
    {
        var p = Problem();
        Assert.Equal(WeekendCover.With, Cover(p, Fri, new() { [L] = Nbtp }));
        Assert.Equal(WeekendCover.With, Cover(p, Sat, new() { [L] = Nbtp, [F] = Nbtp2 })); // Nora may cover W
        Assert.Equal(WeekendCover.Own, Cover(p, Mon, new() { [L] = Nbtp }));
        // L closed: F's provider covers F alone.
        Assert.Equal(WeekendCover.With, Cover(Problem(new HashSet<(int, DateOnly)> { (L, Fri) }), Fri, []));
    }

    [Fact]
    public void A_provider_who_must_work_and_can_cover_only_W_releases_the_pairing()
    {
        // Delta must work Friday and can't cover F, L or B: Delta takes W alone, and F's provider covers F alone.
        var onlyW = NbtpAnywhere((4, F, FacilityPreference.Cannot), (4, L, FacilityPreference.Cannot), (4, B, FacilityPreference.Cannot));
        var p = Problem(facilityPrefs: onlyW, datePrefs: new() { [(4, Fri)] = DatePreference.Must });
        Assert.True(p.MustWorkOnlyAt(W, Fri));
        Assert.Equal(WeekendCover.Own, Cover(p, Fri, new() { [L] = Nbtp }));
        Assert.Equal(WeekendCover.Own, Cover(p, Fri, []));
        Assert.Equal(WeekendCover.With, Cover(p, Sat, new() { [L] = Nbtp })); // no Must on Saturday

        // Able to cover B as well: the pairing stands (Delta can work at B).
        var alsoB = NbtpAnywhere((4, F, FacilityPreference.Cannot), (4, L, FacilityPreference.Cannot));
        var q = Problem(facilityPrefs: alsoB, datePrefs: new() { [(4, Fri)] = DatePreference.Must });
        Assert.False(q.MustWorkOnlyAt(W, Fri));
        Assert.Equal(WeekendCover.With, Cover(q, Fri, new() { [L] = Nbtp }));

        // B closed that day: W is again the only facility Delta can cover.
        var r = Problem(new HashSet<(int, DateOnly)> { (B, Fri) }, alsoB, new() { [(4, Fri)] = DatePreference.Must });
        Assert.True(r.MustWorkOnlyAt(W, Fri));
    }

    [Fact]
    public void A_no_balancing_provider_at_W_releases_the_pairing()
    {
        Assert.Equal(WeekendCover.Own, Cover(Problem(), Fri, new() { [L] = Nbtp, [W] = Nbtp2 }));
        Assert.Equal(WeekendCover.Own, Cover(Problem(), Fri, new() { [W] = Nbtp2 }));
    }

    [Fact]
    public void Fallback_when_the_with_facility_is_closed_or_its_provider_may_not_cover_W()
    {
        // F closed (so only a no-balancing provider covers L).
        Assert.Equal(WeekendCover.Fallback, Cover(Problem(new HashSet<(int, DateOnly)> { (F, Fri) }), Fri, new() { [L] = Nbtp }));

        // Nora at F is not allowed at W; Nolan covers L.
        var noraCannot = Problem(facilityPrefs: NbtpAnywhere((Nbtp2, W, FacilityPreference.Cannot)));
        Assert.Equal(WeekendCover.Fallback, Cover(noraCannot, Fri, new() { [L] = Nbtp, [F] = Nbtp2 }));

        // Alpha (balanced) at F has Cannot at W: W passes to B's provider...
        var alphaCannot = Problem(facilityPrefs: NbtpAnywhere((1, W, FacilityPreference.Cannot)));
        Assert.Equal(WeekendCover.Fallback, Cover(alphaCannot, Fri, new() { [L] = Nbtp }, new() { [F] = 1, [L] = Nbtp }));
        // ...which only the schedule tells; from the no-balancing providers alone the day is just "paired".
        Assert.Equal(WeekendCover.With, Cover(alphaCannot, Fri, new() { [L] = Nbtp }));
        // With B closed it stays With: Alpha has to be kept off F that day.
        var alphaCannotBClosed = Problem(new HashSet<(int, DateOnly)> { (B, Fri) }, NbtpAnywhere((1, W, FacilityPreference.Cannot)));
        Assert.Equal(WeekendCover.With, Cover(alphaCannotBClosed, Fri, new() { [L] = Nbtp }, new() { [F] = 1, [L] = Nbtp }));
    }

    [Fact]
    public void Own_provider_when_no_pairing_can_happen()
    {
        Assert.Equal(WeekendCover.Own, Cover(Problem(new HashSet<(int, DateOnly)> { (F, Fri), (B, Fri) }), Fri, new() { [L] = Nbtp }));
        Assert.Equal(WeekendCover.Own, Cover(Problem(new HashSet<(int, DateOnly)> { (B, Fri) }), Fri, [])); // F's provider covers L

        // The fallback's no-balancing provider is not allowed at W.
        var prefs = NbtpAnywhere((Nbtp2, W, FacilityPreference.Cannot));
        Assert.Equal(WeekendCover.Own, Cover(Problem(facilityPrefs: prefs), Fri, new() { [B] = Nbtp2 }));
    }

    /// <summary>
    /// Every slot filled as the rule wants on an ordinary month: Alpha at F and L, Charlie at B, W by Bravo on weekdays
    /// and by Charlie (B's provider) on weekends; except as overridden (provider 0 removes a slot).
    /// </summary>
    private static List<Assignment> Schedule(ScheduleProblem p, params Assignment[] overrides) =>
        p.Days.SelectMany(d => new[]
            {
                new Assignment(F, d, 1), new Assignment(L, d, 1), new Assignment(B, d, 3),
                new Assignment(W, d, CalendarRules.IsWeekend(d) ? 3 : 2),
            })
            .Where(a => p.RequiresCoverage(a.FacilityId, a.Date))
            .Where(a => !overrides.Any(o => o.FacilityId == a.FacilityId && o.Date == a.Date))
            .Concat(overrides.Where(o => o.ProviderId != 0))
            .ToList();

    private static List<string> RulesBroken(ScheduleProblem p, List<Assignment> s) =>
        Evaluator.Evaluate(p, s).Violations.Select(v => v.Rule).ToList();

    [Fact]
    public void Evaluator_requires_the_fallback_provider_on_an_ordinary_weekend()
    {
        var p = Problem();
        Assert.Empty(RulesBroken(p, Schedule(p)));
        Assert.Equal([Rules.WeekendCoveredWith], RulesBroken(p, Schedule(p, new Assignment(W, Fri, 2))));
    }

    [Fact]
    public void Evaluator_requires_the_with_facility_provider_when_it_covers_it_alone()
    {
        var p = Problem();
        Assert.Equal([Rules.WeekendCoveredWith], RulesBroken(p, Schedule(p, new Assignment(L, Fri, Nbtp))));
        Assert.Empty(RulesBroken(p, Schedule(p, new Assignment(L, Fri, Nbtp), new Assignment(W, Fri, 1))));
        // On a weekday, Alpha at F and W is double booking.
        Assert.Contains(Rules.ProviderDoubleBooked,
            RulesBroken(p, Schedule(p, new Assignment(L, Mon, Nbtp), new Assignment(W, Mon, 1))));
    }

    [Fact]
    public void Evaluator_passes_W_to_the_fallback_when_the_with_facility_provider_cannot_cover_it()
    {
        var p = Problem(facilityPrefs: NbtpAnywhere((1, W, FacilityPreference.Cannot)));
        Assert.Empty(RulesBroken(p, Schedule(p, new Assignment(L, Fri, Nbtp)))); // Charlie (B) keeps W
        Assert.Contains(Rules.WeekendCoveredWith, RulesBroken(p, Schedule(p, new Assignment(L, Fri, Nbtp), new Assignment(W, Fri, 1))));
    }

    [Fact]
    public void Evaluator_rejects_three_facilities_for_one_provider()
    {
        var p = Problem();
        Assert.Contains(Rules.ProviderDoubleBooked, RulesBroken(p, Schedule(p, new Assignment(W, Fri, 1)))); // Alpha at F, L and W
    }

    [Fact]
    public void A_paired_day_counts_once_and_W_on_its_own_counts_as_a_day()
    {
        var rule = Balancing.ActiveRules(Problem()).Single(r => r.Name == Rules.BalanceTotalMonth);
        int Total(ScheduleProblem p, List<Assignment> s) => Balancing.Targets(p, rule, s).Sum(t => t.TargetTenths);
        int Count(ScheduleProblem p, List<Assignment> s, int provider) =>
            Balancing.Measure(p, rule, s).Single(r => r.ProviderId == provider).Count;

        // 28 days of F and B, and W on the 16 weekdays (its 12 weekend days are paired with B): 72 days.
        var p = Problem();
        var s = Schedule(p);
        Assert.InRange(Total(p, s), 718, 722); // shares are rounded per provider
        Assert.Equal(28, Count(p, s, 3)); // B every day; W on weekends is no extra day
        Assert.Equal(16, Count(p, s, 2));

        // Paired with F on Friday instead: Alpha's Friday still counts once, and Charlie's stays 28.
        var s1 = Schedule(p, new Assignment(L, Fri, Nbtp), new Assignment(W, Fri, 1));
        Assert.InRange(Total(p, s1), 718, 722);
        Assert.Equal(28, Count(p, s1, 1));
        Assert.Equal(28, Count(p, s1, 3));

        // B closed on Saturday: W has its own provider then, and that day counts.
        var closedB = Problem(new HashSet<(int, DateOnly)> { (B, Sat) });
        var s2 = Schedule(closedB, new Assignment(W, Sat, 2));
        Assert.InRange(Total(closedB, s2), 718, 722);
        Assert.Equal(27, Count(closedB, s2, 3));
        Assert.Equal(17, Count(closedB, s2, 2));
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
        Assert.True(p.IsOneDayOfWork([F, L], Sat));
        Assert.False(p.IsOneDayOfWork([F, W], Mon));
        Assert.False(p.IsOneDayOfWork([F, L, W], Fri));
        Assert.False(p.IsOneDayOfWork([L, W], Fri));
        Assert.False(p.CountsAsOwnDay(W, Fri, [B, W]));
        Assert.True(p.CountsAsOwnDay(W, Mon, [W]));
    }

    private static FacilityLinks Links(int id, int? coveredWith = null, int? with = null, int? fallback = null) =>
        new(id, $"F{id}", coveredWith, with, fallback);

    [Fact]
    public void Link_checks_accept_the_intended_setup()
    {
        Assert.Empty(ScheduleProblem.LinkProblems([Links(F), Links(L, coveredWith: F), Links(W, with: F, fallback: B), Links(B)]));
        // The weekend-with facility may be the linked one too.
        Assert.Empty(ScheduleProblem.LinkProblems([Links(F), Links(L, coveredWith: F), Links(W, with: L, fallback: B), Links(B)]));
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
    [InlineData("has F20 covered with it")]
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
            "is covered with it" => [Links(F), Links(W, with: F), Links(20, coveredWith: W)],
            "itself covered with" => [Links(F), Links(21), Links(B, coveredWith: 21), Links(W, with: F, fallback: B)],
            "has F20 covered with it" => [Links(F), Links(B), Links(20, coveredWith: B), Links(W, with: F, fallback: B)],
            "only one level" => [Links(F, with: B), Links(B), Links(W, with: F)],
            "named by only one" => [Links(F), Links(W, with: F), Links(20, with: F)],
            _ => throw new ArgumentOutOfRangeException(nameof(expected)),
        };
        Assert.Contains(ScheduleProblem.LinkProblems(all), m => m.Contains(expected));
    }
}
