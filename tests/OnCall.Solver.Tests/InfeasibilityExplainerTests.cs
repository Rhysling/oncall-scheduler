using OnCall.Domain;
using OnCall.Solver;

namespace OnCall.Solver.Tests;

public class InfeasibilityExplainerTests
{
    private static readonly DateOnly Feb1 = new(2027, 2, 1);
    private static readonly DateOnly Feb2 = new(2027, 2, 2);

    private static ScheduleProblem Problem(
        Dictionary<(int, DateOnly), int>? datePrefs = null,
        Dictionary<(int, int), int>? facilityPrefs = null,
        IReadOnlyList<FtePeriod>? fte = null,
        int providerCount = 3) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = Enumerable.Range(1, providerCount).Select(i => new Provider(i, $"P{i}", $"P{i}")).ToList(),
        Facilities = [new(10, "North", "NOR")],
        DatePreferences = datePrefs ?? [],
        FacilityPreferences = facilityPrefs ?? [],
        FtePeriods = fte ?? [],
    };

    private static IReadOnlyList<Conflict> Conflicts(ScheduleProblem p)
    {
        var result = CpSatScheduler.Solve(p, new SolverOptions(TimeLimitSeconds: 20));
        Assert.Equal(SolveStatus.Infeasible, result.Status);
        return result.Conflicts;
    }

    private static (ConflictKind, int?, DateOnly?)[] Shape(Conflict c) =>
        c.Items.Select(i => (i.Kind, i.ProviderId, i.Date)).ToArray();

    [Fact]
    public void Two_musts_on_one_facility_day()
    {
        var c = Assert.Single(Conflicts(Problem(new() { [(1, Feb1)] = DatePreference.Must, [(2, Feb1)] = DatePreference.Must })));
        Assert.Equal([(ConflictKind.Must, 1, Feb1), (ConflictKind.Must, 2, Feb1)], Shape(c));
    }

    [Fact]
    public void Everyone_forbidden_leaves_a_facility_day_uncovered()
    {
        var c = Assert.Single(Conflicts(Problem(new()
        {
            [(1, Feb1)] = DatePreference.Forbidden,
            [(2, Feb1)] = DatePreference.Forbidden,
            [(3, Feb1)] = DatePreference.Forbidden,
        })));
        Assert.Equal(4, c.Items.Count);
        Assert.Contains(c.Items, i => i.Kind == ConflictKind.CoverageNeeded && i.FacilityId == 10 && i.Date == Feb1);
        Assert.Equal(3, c.Items.Count(i => i.Kind == ConflictKind.Forbidden));
    }

    [Fact]
    public void Must_with_cannot_cover_the_only_facility()
    {
        var c = Assert.Single(Conflicts(Problem(
            new() { [(1, Feb1)] = DatePreference.Must },
            new() { [(1, 10)] = FacilityPreference.Cannot })));
        Assert.Equal([ConflictKind.Must, ConflictKind.CannotFacility], c.Items.Select(i => i.Kind).OrderBy(k => k).ToArray());
    }

    [Fact]
    public void Must_on_a_day_the_provider_is_not_active()
    {
        var c = Assert.Single(Conflicts(Problem(
            new() { [(1, Feb1)] = DatePreference.Must },
            fte: [new FtePeriod(1, Feb2, null, 100)])));
        Assert.Equal([(ConflictKind.Must, 1, Feb1), (ConflictKind.Inactive, 1, Feb1)], Shape(c));
    }

    [Fact]
    public void Reports_independent_conflicts_separately_and_leaves_out_unrelated_rules()
    {
        var c = Conflicts(Problem(new()
        {
            [(1, Feb1)] = DatePreference.Must, [(2, Feb1)] = DatePreference.Must,      // conflict on Feb 1
            [(2, Feb2)] = DatePreference.Must, [(3, Feb2)] = DatePreference.Must,      // conflict on Feb 2
            [(1, Feb1.AddDays(5))] = DatePreference.Forbidden,                          // harmless
        }));
        Assert.Equal(2, c.Count);
        Assert.All(c, conflict => Assert.Equal(2, conflict.Items.Count));
        Assert.DoesNotContain(c.SelectMany(x => x.Items), i => i.Kind == ConflictKind.Forbidden);
    }

    [Fact]
    public void Feasible_problem_has_no_conflicts()
    {
        var result = CpSatScheduler.Solve(Problem(), new SolverOptions(TimeLimitSeconds: 20));
        Assert.Equal(SolveStatus.Optimal, result.Status);
        Assert.Empty(result.Conflicts);
    }

    [Fact]
    public void Explanation_can_be_switched_off()
    {
        var problem = Problem(new() { [(1, Feb1)] = DatePreference.Must, [(2, Feb1)] = DatePreference.Must });
        var result = CpSatScheduler.Solve(problem, new SolverOptions(ExplainInfeasibility: false));
        Assert.Equal(SolveStatus.Infeasible, result.Status);
        Assert.Empty(result.Conflicts);
    }
}
