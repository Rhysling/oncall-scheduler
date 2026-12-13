using OnCall.Domain;
using OnCall.Domain.Scoring;
using OnCall.Solver;

namespace OnCall.Solver.Tests;

/// <summary>A departing provider (FTE ending with no return) is left out of balancing by the solver too.</summary>
public class DepartingSolverTests
{
    private static readonly SolverOptions Options = new(TimeLimitSeconds: 20);

    [Fact]
    public void Departing_provider_carries_no_balancing_cost_and_the_objective_still_matches()
    {
        // January 2027. Takagi (id 3) worked all of December but leaves on Jan 12; Alpha and Bravo stay on.
        var dec = Enumerable.Range(1, 31).Select(d => new Assignment(10, new DateOnly(2026, 12, d), 3)).ToList();
        var p = new ScheduleProblem
        {
            Year = 2027,
            Month = 1,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(3, "Takagi", "TAK")],
            Facilities = [new(10, "North", "NOR")],
            FtePeriods = [new FtePeriod(3, new(2026, 1, 1), new(2027, 1, 12), 100)],
            History = dec,
            HistoryStartsOn = new(2026, 12, 1),
        };
        Assert.True(p.IsDeparting(3));

        var result = CpSatScheduler.Solve(p, Options);
        Assert.Equal(SolveStatus.Optimal, result.Status);
        var eval = Evaluator.Evaluate(p, result.Assignments);
        Assert.Empty(eval.Violations);
        Assert.Equal(result.ObjectiveValue, eval.TotalCost); // the solver's objective is exactly the score

        // Takagi is never scored by any balancing rule, whatever January days they end up covering.
        Assert.DoesNotContain(eval.Costs, c => c.ProviderId == 3 && c.Rule.StartsWith("Balance"));
    }
}
