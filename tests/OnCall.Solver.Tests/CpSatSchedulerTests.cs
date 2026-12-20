using OnCall.Domain;
using OnCall.Domain.Samples;
using OnCall.Domain.Scoring;
using OnCall.Solver;

namespace OnCall.Solver.Tests;

public class CpSatSchedulerTests
{
    private static readonly SolverOptions Options = new(TimeLimitSeconds: 20);
    private static readonly DateOnly Feb1 = new(2027, 2, 1);

    /// <summary>
    /// Room for the sample problems to be proven optimal under load. The largest case (seed 5, 15×5) solves in a few
    /// seconds alone, but xUnit runs the solver test classes in parallel and each solve uses 8 workers, so in a full
    /// run it took over 20 s and returned <see cref="SolveStatus.Feasible"/>. The solver stops as soon as it proves
    /// optimality, so the higher limit only costs time when a case would have failed anyway.
    /// </summary>
    private static readonly SolverOptions SampleOptions = new(TimeLimitSeconds: 90);

    /// <summary>
    /// The key property: the solver's objective equals the Evaluator's score of the solver's own output.
    /// </summary>
    [Theory]
    [InlineData(1, 2027, 1, 8, 3)]
    [InlineData(2, 2027, 2, 8, 3)]
    [InlineData(3, 2027, 3, 12, 4)]
    [InlineData(4, 2028, 2, 6, 2)]
    [InlineData(5, 2027, 7, 15, 5)]
    public void Solution_is_feasible_and_objective_matches_evaluator(int seed, int year, int month, int providers, int facilities)
    {
        var problem = SampleProblemFactory.Create(seed, year, month, providers, facilities);
        var result = CpSatScheduler.Solve(problem, SampleOptions);

        Assert.Equal(SolveStatus.Optimal, result.Status);
        var eval = Evaluator.Evaluate(problem, result.Assignments);
        Assert.Empty(eval.Violations);
        Assert.Equal(result.ObjectiveValue, eval.TotalCost);
    }

    [Fact]
    public void A_provider_who_has_left_is_left_out_of_the_largest_deviation_and_the_objective_still_matches()
    {
        // Charlie worked all of January and left; his rolling deviation is fixed and would otherwise be the largest.
        var problem = new ScheduleProblem
        {
            Year = 2027,
            Month = 2,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(3, "Charlie", "CHA")],
            Facilities = [new(10, "North", "NOR")],
            FtePeriods = [new FtePeriod(3, new(2026, 1, 1), new(2027, 1, 31), 100)],
            History = Enumerable.Range(1, 31).Select(d => new Assignment(10, new DateOnly(2027, 1, d), 3)).ToList(),
            HistoryStartsOn = new(2027, 1, 1),
        };
        var result = CpSatScheduler.Solve(problem, Options);

        Assert.Equal(SolveStatus.Optimal, result.Status);
        var eval = Evaluator.Evaluate(problem, result.Assignments);
        Assert.Empty(eval.Violations);
        Assert.Equal(result.ObjectiveValue, eval.TotalCost);
        Assert.DoesNotContain(eval.Costs, c => c.ProviderId == 3 && c.Description.StartsWith("Largest"));
    }

    private static ScheduleProblem TwoProviders(Dictionary<(int, DateOnly), int>? datePrefs = null,
        Dictionary<(int, int), int>? facilityPrefs = null) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA")],
        Facilities = [new(10, "North", "NOR")],
        DatePreferences = datePrefs ?? [],
        FacilityPreferences = facilityPrefs ?? new Dictionary<(int, int), int> { [(1, 10)] = 5, [(2, 10)] = 5 },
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
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA")],
            Facilities = [new(10, "North", "NOR"), new(11, "South", "SOU")],
            FacilityPreferences = new Dictionary<(int, int), int> { [(1, 10)] = 5, [(1, 11)] = 2, [(2, 10)] = 2, [(2, 11)] = 5 },
            // Both providers must work every day, so back-to-back weekends are unavoidable; test preferences only.
            Weights = new ScoringWeights(WeekendHandoff: 0, BackToBackWeekends: 0),
        };
        var result = CpSatScheduler.Solve(problem, Options);
        Assert.Equal(SolveStatus.Optimal, result.Status);
        Assert.Equal(56 * -6, result.ObjectiveValue); // every assignment at pref 5: a credit of (3 − 5) × 3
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
            Providers = [new(1, "Alpha", "ALP")],
            Facilities = [new(10, "North", "NOR")],
            NoCoverageNeeded = new HashSet<(int, DateOnly)> { (10, Feb1) },
        };
        var result = CpSatScheduler.Solve(problem, Options);
        Assert.DoesNotContain(result.Assignments, a => a.Date == Feb1);
        Assert.Equal(27, result.Assignments.Count);
    }

    [Fact]
    public void Solution_without_history_or_staff_changes_also_matches_evaluator()
    {
        var problem = SampleProblemFactory.Create(6, 2027, 4, 10, 3, withHistory: false, withStaffChanges: false);
        var result = CpSatScheduler.Solve(problem, Options);
        Assert.Equal(SolveStatus.Optimal, result.Status);
        Assert.Equal(result.ObjectiveValue, Evaluator.Evaluate(problem, result.Assignments).TotalCost);
    }

    [Fact]
    public void Splits_days_evenly_between_equal_providers()
    {
        var result = CpSatScheduler.Solve(TwoProviders(), Options);
        Assert.Equal(28 * -6, result.ObjectiveValue); // only the pref-5 facility credit: nothing else costs
        Assert.Equal(14, result.Assignments.Count(a => a.ProviderId == 1));
        Assert.Equal(6, result.Assignments.Count(a => a.ProviderId == 1 && CalendarRules.IsWeekend(a.Date)));
    }

    [Fact]
    public void Splits_days_by_fte_and_never_assigns_an_inactive_provider()
    {
        var problem = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA")],
            Facilities = [new(10, "North", "NOR")],
            FtePeriods = [new FtePeriod(2, Feb1.AddDays(14), null, 100)], // Bravo joins Feb 15
        };
        var result = CpSatScheduler.Solve(problem, Options);
        Assert.DoesNotContain(result.Assignments, a => a.ProviderId == 2 && a.Date < Feb1.AddDays(14));
        Assert.Equal(9, result.Assignments.Count(a => a.ProviderId == 2)); // share 9.3
    }

    [Fact]
    public void Compensates_for_history_in_the_rolling_window()
    {
        // Alpha worked 10 January days, Bravo none. Over Dec–Feb, each should end near 19.
        var problem = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA")],
            Facilities = [new(10, "North", "NOR")],
            History = Enumerable.Range(1, 10).Select(i => new Assignment(10, new DateOnly(2027, 1, i), 1)).ToList(),
            Weights = new ScoringWeights(BalanceTotalMonth: 0),
        };
        var result = CpSatScheduler.Solve(problem, Options);
        Assert.Equal(9, result.Assignments.Count(a => a.ProviderId == 1));
        Assert.Equal(19, result.Assignments.Count(a => a.ProviderId == 2));
    }

    private static readonly ScoringWeights WeekendOnly = new(
        DatePreference: 0, FacilityPreference: 0,
        BalanceTotalMonth: 0, BalanceTotalRolling: 0, BalanceWeekendRolling: 0, BalanceHolidayRolling: 0);

    [Fact]
    public void Keeps_weekends_whole_and_alternates_them()
    {
        var problem = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA")],
            Facilities = [new(10, "North", "NOR")],
            Weights = WeekendOnly,
        };
        var result = CpSatScheduler.Solve(problem, Options);
        Assert.Equal(0, result.ObjectiveValue);

        var weekendOwners = WeekendRules.WeekendsAround(problem).Skip(1)
            .Select(w => result.Assignments.Where(a => w.Days.Contains(a.Date)).Select(a => a.ProviderId).Distinct().Single())
            .ToList();
        for (var i = 1; i < weekendOwners.Count; i++)
            Assert.NotEqual(weekendOwners[i - 1], weekendOwners[i]);
    }

    [Fact]
    public void Continues_a_weekend_that_started_in_the_previous_month()
    {
        // May 2027 starts on a Saturday. Alpha covered Fri Apr 30, so Alpha should take May 1–2.
        var problem = new ScheduleProblem
        {
            Year = 2027, Month = 5,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA")],
            Facilities = [new(10, "North", "NOR")],
            History = [new Assignment(10, new DateOnly(2027, 4, 30), 1)],
            Weights = WeekendOnly,
        };
        var result = CpSatScheduler.Solve(problem, Options);
        Assert.Contains(new Assignment(10, new DateOnly(2027, 5, 1), 1), result.Assignments);
        Assert.Contains(new Assignment(10, new DateOnly(2027, 5, 2), 1), result.Assignments);
        Assert.Equal(result.ObjectiveValue, Evaluator.Evaluate(problem, result.Assignments).TotalCost);
    }

    /// <summary>
    /// Alpha must work Friday, Bravo must work Saturday, and Alpha strongly prefers Sunday (22 points if missed).
    /// Without the split-weekend rule, A-B-A (two handoffs, 40) beats A-B-B (one handoff + missed preference, 42);
    /// with it, the split costs 60 more, so Sunday goes to Bravo.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Keeps_the_two_days_of_a_shared_weekend_together(bool fridayInHistory)
    {
        var (fri, sat, sun) = fridayInHistory
            ? (new DateOnly(2027, 4, 30), new DateOnly(2027, 5, 1), new DateOnly(2027, 5, 2)) // May 2027 starts on a Saturday
            : (new DateOnly(2027, 2, 5), new DateOnly(2027, 2, 6), new DateOnly(2027, 2, 7));
        var datePrefs = new Dictionary<(int, DateOnly), int>
        {
            [(2, sat)] = DatePreference.Must,
            [(1, sun)] = DatePreference.PreferStrongly,
        };
        if (!fridayInHistory) datePrefs[(1, fri)] = DatePreference.Must;
        var problem = new ScheduleProblem
        {
            Year = sat.Year, Month = sat.Month,
            Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA")],
            Facilities = [new(10, "North", "NOR")],
            History = fridayInHistory ? [new Assignment(10, fri, 1)] : [],
            DatePreferences = datePrefs,
            Weights = WeekendOnly with { DatePreference = 11, BackToBackWeekends = 0 },
        };
        var result = CpSatScheduler.Solve(problem, Options);
        Assert.Equal(SolveStatus.Optimal, result.Status);
        Assert.Contains(new Assignment(10, sun, 2), result.Assignments);
        var eval = Evaluator.Evaluate(problem, result.Assignments);
        Assert.Empty(eval.Violations);
        Assert.Equal(result.ObjectiveValue, eval.TotalCost);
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
