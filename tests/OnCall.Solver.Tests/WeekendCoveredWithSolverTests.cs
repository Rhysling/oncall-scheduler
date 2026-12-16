using OnCall.Domain;
using OnCall.Domain.Scoring;
using OnCall.Solver;

namespace OnCall.Solver.Tests;

/// <summary>
/// A weekend-covered facility W (12) covered on weekends with F (10), whose linked facility is L (11), with fallback
/// B (13). On a weekend day a no-balancing provider covers L, F's provider covers W too; with F closed, B's does.
/// </summary>
public class WeekendCoveredWithSolverTests
{
    private static readonly SolverOptions Options = new(TimeLimitSeconds: 20);
    private const int F = 10, L = 11, W = 12, B = 13, Nbtp = 7;
    private static readonly DateOnly Fri = new(2027, 2, 5);

    /// <summary>February 2027: balanced providers 1–6, NBTP Nolan who covers L on Fridays (and nothing else).</summary>
    private static ScheduleProblem Problem(IReadOnlySet<(int, DateOnly)>? noCoverage = null,
        Dictionary<(int, int), int>? facilityPrefs = null, IReadOnlyList<Assignment>? pins = null, bool nbtpOnFridays = true)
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
        };
    }

    private static SolveResult SolveChecked(ScheduleProblem p)
    {
        var result = CpSatScheduler.Solve(p, Options);
        Assert.Equal(SolveStatus.Optimal, result.Status);
        var eval = Evaluator.Evaluate(p, result.Assignments);
        Assert.Empty(eval.Violations);
        Assert.Equal(result.ObjectiveValue, eval.TotalCost);
        return result;
    }

    private static int? At(SolveResult r, int facilityId, DateOnly d) =>
        r.Assignments.Where(a => a.FacilityId == facilityId && a.Date == d).Select(a => (int?)a.ProviderId).SingleOrDefault();

    [Fact]
    public void On_Fridays_the_with_facility_provider_covers_W_and_otherwise_W_has_its_own()
    {
        var p = Problem();
        var r = SolveChecked(p);
        foreach (var d in p.Days)
        {
            if (d.DayOfWeek == DayOfWeek.Friday)
            {
                Assert.Equal(Nbtp, At(r, L, d));
                Assert.Equal(At(r, F, d), At(r, W, d));
            }
            else
            {
                Assert.Equal(At(r, F, d), At(r, L, d));
                Assert.NotEqual(At(r, F, d), At(r, W, d));
                Assert.NotEqual(At(r, B, d), At(r, W, d));
            }
        }
    }

    [Fact]
    public void Paired_days_are_left_out_of_the_total_to_share()
    {
        // 28 days × 3 counted facilities (F, W, B) − the 4 paired Fridays = 80 days for the 6 balanced providers.
        var p = Problem();
        var r = SolveChecked(p);
        var rule = Balancing.ActiveRules(p).Single(x => x.Name == Rules.BalanceTotalMonth);
        var rows = Balancing.Measure(p, rule, r.Assignments);
        Assert.InRange(rows.Sum(x => x.TargetTenths), 797, 803); // shares are rounded per provider
        Assert.Equal(80, rows.Sum(x => x.Count));
    }

    [Fact]
    public void With_the_with_facility_closed_the_fallback_provider_covers_W()
    {
        var p = Problem(new HashSet<(int, DateOnly)> { (F, Fri) });
        var r = SolveChecked(p);
        Assert.Null(At(r, F, Fri));
        Assert.Equal(Nbtp, At(r, L, Fri)); // L needs a no-balancing provider when its host is closed
        Assert.Equal(At(r, B, Fri), At(r, W, Fri));
    }

    [Fact]
    public void With_both_partners_closed_W_has_its_own_provider()
    {
        var p = Problem(new HashSet<(int, DateOnly)> { (F, Fri), (B, Fri) });
        var r = SolveChecked(p);
        Assert.NotNull(At(r, W, Fri));
    }

    [Fact]
    public void Without_the_no_balancing_provider_nothing_is_paired()
    {
        var p = Problem(nbtpOnFridays: false);
        var r = SolveChecked(p);
        Assert.DoesNotContain(r.Assignments, a => a.ProviderId == Nbtp);
        foreach (var d in p.Days) Assert.NotEqual(At(r, F, d), At(r, W, d));
    }

    [Fact]
    public void Cannot_at_W_keeps_a_provider_off_the_with_facility_on_paired_days()
    {
        var p = Problem(facilityPrefs: new() { [(1, W)] = FacilityPreference.Cannot, [(1, F)] = FacilityPreference.Highest });
        var r = SolveChecked(p);
        foreach (var d in p.Days.Where(d => d.DayOfWeek == DayOfWeek.Friday))
            Assert.NotEqual(1, At(r, F, d));
        Assert.Contains(r.Assignments, a => a.ProviderId == 1 && a.FacilityId == F); // still at F on other days
    }

    [Fact]
    public void Infeasible_pairing_is_explained()
    {
        // Only P1 can cover F and P1 cannot cover W: on Fridays (Nolan at L) P1 would have to take W too.
        var prefs = new Dictionary<(int, int), int> { [(1, W)] = FacilityPreference.Cannot };
        for (var i = 2; i <= 6; i++) prefs[(i, F)] = FacilityPreference.Cannot;
        var pins = new[] { new Assignment(L, Fri, Nbtp) };
        var r = CpSatScheduler.Solve(Problem(facilityPrefs: prefs, pins: pins), Options);
        Assert.Equal(SolveStatus.Infeasible, r.Status);
        Assert.Contains(r.Conflicts, c => c.Items.Any(i => i.Kind == ConflictKind.WeekendCoveredWith));
    }
}
