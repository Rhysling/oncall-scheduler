using OnCall.Domain;
using OnCall.Domain.Samples;
using OnCall.Domain.Scoring;
using OnCall.Solver;

namespace OnCall.Solver.Tests;

public class CpSatSchedulerTests
{
    private static readonly SolverOptions Options = new(TimeLimitSeconds: 20);
    private static readonly DateOnly Feb1 = new(2027, 2, 1);

    /// <summary>The key property: the solver's objective equals the Evaluator's score of the solver's own output.</summary>
    [Theory]
    [InlineData(1, 2027, 1, 8, 3)]
    [InlineData(2, 2027, 2, 8, 3)]
    [InlineData(3, 2027, 3, 12, 4)]
    [InlineData(4, 2028, 2, 6, 2)]
    [InlineData(5, 2027, 7, 15, 5)]
    public void Solution_is_feasible_and_objective_matches_evaluator(int seed, int year, int month, int providers, int facilities)
    {
        var problem = SampleProblemFactory.Create(seed, year, month, providers, facilities);
        var result = CpSatScheduler.Solve(problem, Options);

        Assert.Equal(SolveStatus.Optimal, result.Status);
        var eval = Evaluator.Evaluate(problem, result.Assignments);
        Assert.Empty(eval.Violations);
        Assert.Equal(result.ObjectiveValue, eval.TotalCost);
    }

    private static ScheduleProblem TwoProviders(Dictionary<(int, DateOnly), int>? datePrefs = null,
        Dictionary<(int, int), int>? facilityPrefs = null) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = [new(1, "Alpha"), new(2, "Bravo")],
        Facilities = [new(10, "North")],
        DatePreferences = datePrefs ?? [],
        FacilityPreferences = facilityPrefs ?? [],
    };

    [Fact]
    public void Honors_must_and_forbidden_dates()
    {
        var problem = TwoProviders(new()
        {
            [(1, Feb1)] = DatePreference.Must,
            [(1, Feb1.AddDays(1))] = DatePreference.Forbidden,
        });
        var result = CpSatScheduler.Solve(problem, Options);
        Assert.Contains(new Assignment(10, Feb1, 1), result.Assignments);
        Assert.Contains(new Assignment(10, Feb1.AddDays(1), 2), result.Assignments);
    }

    [Fact]
    public void Prefers_the_higher_facility_preference_without_forcing_it()
    {
        var problem = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha"), new(2, "Bravo")],
            Facilities = [new(10, "North"), new(11, "South")],
            FacilityPreferences = new Dictionary<(int, int), int> { [(1, 10)] = 5, [(1, 11)] = 2, [(2, 10)] = 2, [(2, 11)] = 5 },
        };
        var result = CpSatScheduler.Solve(problem, Options);
        Assert.Equal(SolveStatus.Optimal, result.Status);
        Assert.Equal(0, result.ObjectiveValue);
        Assert.All(result.Assignments, a => Assert.Equal(a.ProviderId == 1 ? 10 : 11, a.FacilityId));
    }

    [Fact]
    public void Reports_infeasible_when_nobody_can_cover_a_day()
    {
        var problem = TwoProviders(new()
        {
            [(1, Feb1)] = DatePreference.Forbidden,
            [(2, Feb1)] = DatePreference.Forbidden,
        });
        Assert.Equal(SolveStatus.Infeasible, CpSatScheduler.Solve(problem, Options).Status);
    }

    [Fact]
    public void Reports_infeasible_when_two_providers_must_cover_one_facility_on_the_same_day()
    {
        var problem = TwoProviders(new()
        {
            [(1, Feb1)] = DatePreference.Must,
            [(2, Feb1)] = DatePreference.Must,
        });
        Assert.Equal(SolveStatus.Infeasible, CpSatScheduler.Solve(problem, Options).Status);
    }

    [Fact]
    public void Leaves_facility_days_that_need_no_coverage_empty()
    {
        var problem = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha")],
            Facilities = [new(10, "North")],
            NoCoverageNeeded = new HashSet<(int, DateOnly)> { (10, Feb1) },
        };
        var result = CpSatScheduler.Solve(problem, Options);
        Assert.DoesNotContain(result.Assignments, a => a.Date == Feb1);
        Assert.Equal(27, result.Assignments.Count);
    }

    [Fact]
    public void Rejects_invalid_input_without_solving()
    {
        var problem = TwoProviders(new() { [(1, Feb1)] = 42 });
        var result = CpSatScheduler.Solve(problem, Options);
        Assert.Equal(SolveStatus.Invalid, result.Status);
        Assert.NotEmpty(result.Errors);
    }
}
