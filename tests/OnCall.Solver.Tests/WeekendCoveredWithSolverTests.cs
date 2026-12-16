using OnCall.Domain;
using OnCall.Domain.Scoring;
using OnCall.Solver;

namespace OnCall.Solver.Tests;

/// <summary>
/// A weekend-covered facility W (12, SLH) covered on weekends with F (10, AH), which has L (11, SEO) covered with it
/// every day, with fallback B (13, MBMC). On a weekend day a no-balancing provider covers L, F's provider covers F
/// alone and takes W too (unless they can't); otherwise B's provider takes W.
/// </summary>
public class WeekendCoveredWithSolverTests
{
    private static readonly SolverOptions Options = new(TimeLimitSeconds: 20);
    private const int F = 10, L = 11, W = 12, B = 13, Nbtp = 7;
    private static readonly DateOnly Fri = new(2027, 2, 5);

    /// <summary>
    /// February 2027: balanced providers 1–6, and NBTP Nolan, who may cover only L, and only on Fridays (when
    /// <paramref name="nbtpOnFridays"/>).
    /// </summary>
    private static ScheduleProblem Problem(IReadOnlySet<(int, DateOnly)>? noCoverage = null,
        Dictionary<(int, int), int>? facilityPrefs = null, IReadOnlyList<Assignment>? pins = null, bool nbtpOnFridays = false,
        Dictionary<(int, DateOnly), int>? datePrefs = null)
    {
        var prefs = new Dictionary<(int, int), int>
        {
            [(Nbtp, F)] = FacilityPreference.Cannot, [(Nbtp, W)] = FacilityPreference.Cannot, [(Nbtp, B)] = FacilityPreference.Cannot,
        };
        foreach (var (k, v) in facilityPrefs ?? []) prefs[k] = v;
        return new ScheduleProblem
        {
            Year = 2027,
            Month = 2,
            Providers = Enumerable.Range(1, 6).Select(i => new Provider(i, $"P{i}", $"P{i}"))
                .Append(new Provider(Nbtp, "Nolan", "NOL", NoBalancing: true)).ToList(),
            Facilities = [new(F, "With", "WTH"), new(L, "Linked", "LNK", CoveredWithId: F),
                new(W, "Weekend", "WKD", WeekendWithId: F, WeekendFallbackId: B), new(B, "Fallback", "FBK")],
            FacilityPreferences = prefs,
            NoCoverageNeeded = noCoverage ?? new HashSet<(int, DateOnly)>(),
            AdHocRules = nbtpOnFridays
                ? [new DayOfWeekRule(Nbtp, new HashSet<DayOfWeek> { DayOfWeek.Friday }, DatePreference.Prefer) { Id = 1 }]
                : [],
            Pins = pins ?? [],
            DatePreferences = datePrefs ?? [],
        };
    }

    /// <summary>
    /// Solves and checks the result against the Evaluator. <paramref name="optimal"/> false accepts a feasible result:
    /// for months whose days don't share out evenly, proving optimality can take longer than the time limit.
    /// </summary>
    private static SolveResult SolveChecked(ScheduleProblem p, bool optimal = true)
    {
        var result = CpSatScheduler.Solve(p, Options);
        if (optimal) Assert.Equal(SolveStatus.Optimal, result.Status);
        else Assert.Contains(result.Status, new[] { SolveStatus.Optimal, SolveStatus.Feasible });
        var eval = Evaluator.Evaluate(p, result.Assignments);
        Assert.Empty(eval.Violations);
        Assert.Equal(result.ObjectiveValue, eval.TotalCost);
        return result;
    }

    private static int? At(SolveResult r, int facilityId, DateOnly d) =>
        r.Assignments.Where(a => a.FacilityId == facilityId && a.Date == d).Select(a => (int?)a.ProviderId).SingleOrDefault();

    [Fact]
    public void On_ordinary_weekends_the_fallback_provider_covers_W()
    {
        var p = Problem();
        var r = SolveChecked(p);
        Assert.DoesNotContain(r.Assignments, a => a.ProviderId == Nbtp);
        foreach (var d in p.Days)
        {
            Assert.Equal(At(r, F, d), At(r, L, d));
            if (CalendarRules.IsWeekend(d)) Assert.Equal(At(r, B, d), At(r, W, d));
            else
            {
                Assert.NotEqual(At(r, B, d), At(r, W, d));
                Assert.NotEqual(At(r, F, d), At(r, W, d));
            }
        }
    }

    [Fact]
    public void With_a_no_balancing_provider_at_the_linked_facility_the_with_facility_provider_covers_W()
    {
        var p = Problem(nbtpOnFridays: true);
        var r = SolveChecked(p);
        foreach (var d in p.Days.Where(CalendarRules.IsWeekend))
        {
            if (d.DayOfWeek == DayOfWeek.Friday)
            {
                Assert.Equal(Nbtp, At(r, L, d));
                Assert.Equal(At(r, F, d), At(r, W, d));
            }
            else Assert.Equal(At(r, B, d), At(r, W, d));
        }
    }

    [Fact]
    public void Paired_days_are_left_out_of_the_total_to_share()
    {
        // 28 days of F and B, and W on its 16 weekdays (paired with F or B on the 12 weekend days) = 72 days.
        var p = Problem(nbtpOnFridays: true);
        var r = SolveChecked(p);
        var rule = Balancing.ActiveRules(p).Single(x => x.Name == Rules.BalanceTotalMonth);
        var rows = Balancing.Measure(p, rule, r.Assignments);
        Assert.InRange(rows.Sum(x => x.TargetTenths), 717, 723); // shares are rounded per provider
        Assert.Equal(72, rows.Sum(x => x.Count));
    }

    [Fact]
    public void A_with_facility_provider_who_cannot_cover_W_passes_it_to_the_fallback()
    {
        var p = Problem(facilityPrefs: new() { [(1, W)] = FacilityPreference.Cannot },
            pins: [new Assignment(F, Fri, 1), new Assignment(L, Fri, Nbtp)], nbtpOnFridays: true);
        var r = SolveChecked(p);
        Assert.Equal(1, At(r, F, Fri));
        Assert.Equal(At(r, B, Fri), At(r, W, Fri));
    }

    [Fact]
    public void Cannot_at_W_keeps_a_provider_off_the_fallback_on_paired_days()
    {
        var p = Problem(facilityPrefs: new() { [(1, W)] = FacilityPreference.Cannot, [(1, B)] = FacilityPreference.Highest });
        var r = SolveChecked(p);
        foreach (var d in p.Days.Where(CalendarRules.IsWeekend))
            Assert.NotEqual(1, At(r, B, d));
        Assert.Contains(r.Assignments, a => a.ProviderId == 1 && a.FacilityId == B); // still at B on weekdays
    }

    [Fact]
    public void With_the_with_facility_closed_the_fallback_provider_covers_W()
    {
        // L closed too (otherwise only a no-balancing provider could cover it). 71 days for 6 providers.
        var p = Problem(new HashSet<(int, DateOnly)> { (F, Fri), (L, Fri) });
        var r = SolveChecked(p, optimal: false);
        Assert.Null(At(r, F, Fri));
        Assert.Equal(At(r, B, Fri), At(r, W, Fri));
    }

    [Fact]
    public void With_the_fallback_closed_W_has_its_own_provider()
    {
        var p = Problem(new HashSet<(int, DateOnly)> { (B, Fri) });
        var r = SolveChecked(p);
        Assert.NotNull(At(r, W, Fri));
        Assert.NotEqual(At(r, F, Fri), At(r, W, Fri));
    }

    [Fact]
    public void A_provider_who_must_work_and_can_cover_only_W_takes_it_alone()
    {
        // As on New Year's Day 2027: the NBTP must cover L, so F's provider covers F alone and would take W, but P6 must
        // work and can cover only W. P6 takes W; F's provider covers F alone.
        var p = Problem(facilityPrefs: new()
            {
                [(6, F)] = FacilityPreference.Cannot, [(6, L)] = FacilityPreference.Cannot, [(6, B)] = FacilityPreference.Cannot,
            },
            pins: [new Assignment(L, Fri, Nbtp)], nbtpOnFridays: true,
            datePrefs: new() { [(6, Fri)] = DatePreference.Must, [(Nbtp, Fri)] = DatePreference.Must });
        var r = SolveChecked(p, optimal: false);
        Assert.Equal(Nbtp, At(r, L, Fri));
        Assert.Equal(6, At(r, W, Fri));
        Assert.NotEqual(6, At(r, F, Fri));
        Assert.NotEqual(At(r, F, Fri), At(r, B, Fri));
    }

    [Fact]
    public void Infeasible_pairing_is_explained()
    {
        // Only P1 can cover B and P1 cannot cover W: on weekends P1 would have to take W too.
        var prefs = new Dictionary<(int, int), int> { [(1, W)] = FacilityPreference.Cannot };
        for (var i = 2; i <= 6; i++) prefs[(i, B)] = FacilityPreference.Cannot;
        var r = CpSatScheduler.Solve(Problem(facilityPrefs: prefs), Options);
        Assert.Equal(SolveStatus.Infeasible, r.Status);
        Assert.Contains(r.Conflicts, c => c.Items.Any(i => i.Kind == ConflictKind.WeekendCoveredWith));
    }
}
