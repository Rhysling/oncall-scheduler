using OnCall.Domain;
using OnCall.Domain.Scoring;
using OnCall.Solver;

namespace OnCall.Solver.Tests;

/// <summary>
/// A linked facility (L = 11) covered with its host (H = 10): a no-balancing provider covers L alone, otherwise the
/// provider at H covers both.
/// </summary>
public class CoveredWithSolverTests
{
    private static readonly SolverOptions Options = new(TimeLimitSeconds: 20);
    private const int H = 10, L = 11, Other = 12, Nbtp = 7;
    private static readonly DateOnly Feb1 = new(2027, 2, 1); // a Monday

    /// <summary>February 2027: balanced providers 1–4, NBTP 7, facilities H, L (covered with H) and Other.</summary>
    private static ScheduleProblem Problem(Dictionary<(int, DateOnly), int>? datePrefs = null,
        Dictionary<(int, int), int>? facilityPrefs = null, IReadOnlySet<(int, DateOnly)>? noCoverage = null,
        IReadOnlyList<AdHocRule>? rules = null, IReadOnlyList<Assignment>? pins = null, bool nbtp = true) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = Enumerable.Range(1, 4).Select(i => new Provider(i, $"P{i}", $"P{i}"))
            .Concat(nbtp ? [new Provider(Nbtp, "Nolan", "NOL", NoBalancing: true)] : [])
            .ToList(),
        Facilities = [new(H, "Host", "HST"), new(L, "Linked", "LNK", CoveredWithId: H), new(Other, "Other", "OTH")],
        DatePreferences = datePrefs ?? [],
        FacilityPreferences = facilityPrefs ?? [],
        NoCoverageNeeded = noCoverage ?? new HashSet<(int, DateOnly)>(),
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

    private static int? At(SolveResult r, int facilityId, DateOnly d) =>
        r.Assignments.Where(a => a.FacilityId == facilityId && a.Date == d).Select(a => (int?)a.ProviderId).SingleOrDefault();

    [Fact]
    public void Without_a_no_balancing_provider_the_host_provider_covers_both_every_day()
    {
        var p = Problem(nbtp: false);
        var r = SolveChecked(p);
        foreach (var d in p.Days) Assert.Equal(At(r, H, d), At(r, L, d));
    }

    [Fact]
    public void No_balancing_provider_covers_the_linked_facility_alone_on_their_days()
    {
        // Nolan prefers Mondays; the linked facility is theirs those days, and the host's provider covers only the host.
        var rules = new AdHocRule[] { new DayOfWeekRule(Nbtp, new HashSet<DayOfWeek> { DayOfWeek.Monday }, DatePreference.Prefer) { Id = 1 } };
        var p = Problem(rules: rules, facilityPrefs: new() { [(Nbtp, H)] = FacilityPreference.Cannot, [(Nbtp, Other)] = FacilityPreference.Cannot });
        var r = SolveChecked(p);
        foreach (var d in p.Days)
        {
            if (d.DayOfWeek == DayOfWeek.Monday)
            {
                Assert.Equal(Nbtp, At(r, L, d));
                Assert.NotEqual(Nbtp, At(r, H, d));
            }
            else Assert.Equal(At(r, H, d), At(r, L, d));
        }
    }

    [Fact]
    public void A_double_day_counts_once_for_balancing()
    {
        // 4 providers, 2 unlinked facilities (H, Other) for 28 days: 56 days to share, 14 each. L adds nothing.
        var p = Problem(nbtp: false);
        var r = SolveChecked(p);
        foreach (var rule in Balancing.ActiveRules(p).Where(x => x.Name == Rules.BalanceTotalMonth))
        foreach (var row in Balancing.Measure(p, rule, r.Assignments))
        {
            Assert.Equal(140, row.TargetTenths);
            Assert.Equal(14, row.Count);
        }
    }

    [Fact]
    public void Cannot_at_the_linked_facility_keeps_a_provider_off_the_host_too()
    {
        var p = Problem(nbtp: false, facilityPrefs: new() { [(1, L)] = FacilityPreference.Cannot });
        var r = SolveChecked(p);
        Assert.DoesNotContain(r.Assignments, a => a.ProviderId == 1 && a.FacilityId == H);
    }

    [Fact]
    public void Linked_facility_with_its_host_closed_needs_a_no_balancing_provider()
    {
        var closed = new HashSet<(int, DateOnly)> { (H, Feb1) };
        var r = CpSatScheduler.Solve(Problem(nbtp: false, noCoverage: closed), Options);
        Assert.Equal(SolveStatus.Infeasible, r.Status);
        Assert.Contains(r.Conflicts, c => c.Items.Any(i => i.Kind == ConflictKind.CoveredWith));

        // With a no-balancing provider who prefers that date, it solves.
        var ok = SolveChecked(Problem(noCoverage: closed, datePrefs: new() { [(Nbtp, Feb1)] = DatePreference.Prefer }));
        Assert.Equal(Nbtp, At(ok, L, Feb1));
        Assert.Null(At(ok, H, Feb1));
    }

    [Fact]
    public void Must_and_monthly_limits_count_a_double_day_once()
    {
        // P1 must work Feb 1 and may work at most 10 days: a double day is one of them.
        var rules = new AdHocRule[] { new MonthlyLimitRule(1, null, 10, RuleStrength.Hard) { Id = 2 } };
        var p = Problem(nbtp: false, rules: rules, datePrefs: new() { [(1, Feb1)] = DatePreference.Must },
            facilityPrefs: new() { [(1, H)] = FacilityPreference.Highest });
        var r = SolveChecked(p);
        var days = r.Assignments.Where(a => a.ProviderId == 1).Select(a => a.Date).Distinct().Count();
        Assert.True(days <= 10);
        Assert.True(r.Assignments.Count(a => a.ProviderId == 1) > days); // some double days
    }

    [Fact]
    public void No_balancing_provider_at_the_host_takes_the_linked_facility_only_if_allowed_there()
    {
        // Nolan prefers the host (allowed there every day) but cannot cover the linked facility: they never take the
        // host, because whoever covers the host must also cover the linked facility.
        var p = Problem(facilityPrefs: new() { [(Nbtp, H)] = 5, [(Nbtp, L)] = FacilityPreference.Cannot });
        var r = SolveChecked(p);
        Assert.DoesNotContain(r.Assignments, a => a.ProviderId == Nbtp);

        // Allowed at both: they take both every day.
        var both = SolveChecked(Problem(facilityPrefs: new() { [(Nbtp, H)] = 5, [(Nbtp, L)] = 4 }));
        Assert.All(both.Assignments.Where(a => a.FacilityId is H or L), a => Assert.Equal(Nbtp, a.ProviderId));
    }
}
