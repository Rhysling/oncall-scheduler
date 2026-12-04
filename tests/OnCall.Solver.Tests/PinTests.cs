using OnCall.Domain;
using OnCall.Domain.Samples;
using OnCall.Domain.Scoring;
using OnCall.Solver;

namespace OnCall.Solver.Tests;

public class PinTests
{
    private static readonly SolverOptions Options = new(TimeLimitSeconds: 20);
    private static readonly DateOnly Feb1 = new(2027, 2, 1);

    [Fact]
    public void Pinned_assignments_are_kept_and_the_rest_is_still_optimal_for_them()
    {
        var problem = SampleProblemFactory.Create(seed: 4, 2027, 2, providerCount: 9, facilityCount: 3);
        var free = CpSatScheduler.Solve(problem, Options);

        // Pin the first week to something different from the free solution: provider at facility 1 shifted by one.
        var pins = free.Assignments.Where(a => a.Date.Day <= 7 && a.FacilityId == 1)
            .Select(a => a with { ProviderId = problem.Providers.First(p => p.Id != a.ProviderId && problem.IsEligible(p.Id, a.FacilityId, a.Date)
                && !free.Assignments.Any(o => o.Date == a.Date && o.ProviderId == p.Id && o.FacilityId != a.FacilityId)).Id })
            .ToList();
        var pinned = CpSatScheduler.Solve(problem.WithPins(pins), Options);

        Assert.True(pinned.Status is SolveStatus.Optimal or SolveStatus.Feasible);
        Assert.All(pins, pin => Assert.Contains(pin, pinned.Assignments));
        Assert.True(pinned.ObjectiveValue >= free.ObjectiveValue); // pins can only cost
        Assert.Equal(pinned.ObjectiveValue, Evaluator.Evaluate(problem, pinned.Assignments).TotalCost);
    }

    [Fact]
    public void A_pin_that_breaks_a_hard_rule_is_named_in_the_conflict()
    {
        var problem = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA")],
            Facilities = [new(10, "North", "NOR")],
            DatePreferences = new Dictionary<(int, DateOnly), int> { [(1, Feb1)] = DatePreference.Forbidden },
        }.WithPins([new Assignment(10, Feb1, 1)]);

        var result = CpSatScheduler.Solve(problem, Options);
        Assert.Equal(SolveStatus.Infeasible, result.Status);
        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal([ConflictKind.Forbidden, ConflictKind.Pinned], conflict.Items.Select(i => i.Kind).OrderBy(k => k).ToArray());
    }

    [Fact]
    public void Pins_on_days_without_coverage_or_doubled_up_are_rejected()
    {
        var problem = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA")],
            Facilities = [new(10, "North", "NOR")],
            NoCoverageNeeded = new HashSet<(int, DateOnly)> { (10, Feb1) },
        }.WithPins([new Assignment(10, Feb1, 1), new Assignment(10, Feb1.AddDays(1), 1), new Assignment(10, Feb1.AddDays(1), 2)]);

        var errors = problem.Validate();
        Assert.Contains(errors, e => e.Contains("needs no coverage"));
        Assert.Contains(errors, e => e.Contains("more than one pinned provider"));
        Assert.Equal(SolveStatus.Invalid, CpSatScheduler.Solve(problem, Options).Status);
    }

    [Fact]
    public void Backup_checks_flag_backups_who_cannot_step_in()
    {
        var problem = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(3, "Charlie", "CHA")],
            Facilities = [new(10, "North", "NOR"), new(11, "South", "SOU")],
            DatePreferences = new Dictionary<(int, DateOnly), int> { [(3, Feb1)] = DatePreference.Forbidden },
            FacilityPreferences = new Dictionary<(int, int), int> { [(3, 11)] = FacilityPreference.Cannot },
        };
        var warnings = BackupChecks.Check(problem, [
            new BackupSlot(10, Feb1, 1, 2),                // Bravo is primary at South that day
            new BackupSlot(11, Feb1, 2, 3),                // Charlie: Forbidden that day, and Cannot cover South
            new BackupSlot(10, Feb1.AddDays(1), 1, 2),     // fine
        ]);
        Assert.Equal(3, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("also the primary at South"));
        Assert.Contains(warnings, w => w.Contains("Forbidden"));
        Assert.Contains(warnings, w => w.Contains("cannot cover South"));
    }
}
