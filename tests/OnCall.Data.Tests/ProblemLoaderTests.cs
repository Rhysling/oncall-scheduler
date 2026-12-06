using OnCall.Domain;
using OnCall.Domain.Samples;
using OnCall.Domain.Scoring;
using OnCall.Solver;

namespace OnCall.Data.Tests;

public class ProblemLoaderTests
{
    /// <summary>Writes a sample problem into an empty database. Ids come out 1..n in order, matching the sample.</summary>
    private static void Seed(TestDb t, ScheduleProblem p)
    {
        foreach (var provider in p.Providers) Assert.Equal(provider.Id, t.Reference.AddProvider(provider.Name, provider.ShortName));
        foreach (var facility in p.Facilities) Assert.Equal(facility.Id, t.Reference.AddFacility(facility.Name, facility.Code));
        foreach (var group in p.FtePeriods.GroupBy(x => x.ProviderId)) t.Reference.SetFtePeriods(group.Key, group);
        foreach (var ((providerId, date), value) in p.DatePreferences) t.Preferences.SetDatePreference(providerId, date, value);
        foreach (var ((providerId, facilityId), value) in p.FacilityPreferences) t.Preferences.SetFacilityPreference(providerId, facilityId, value);
        foreach (var (facilityId, date) in p.NoCoverageNeeded) t.Reference.SetClosure(facilityId, date);
        foreach (var h in p.Holidays) t.Reference.SetHoliday(h, "holiday");
        t.Schedules.ImportHistory(p.History);
        foreach (var rule in p.AdHocRules) Assert.Equal(rule.Id, t.Rules.Add(rule));
        t.Settings.SetWeights(p.Weights);
    }

    [Fact]
    public void Loaded_problem_solves_and_scores_exactly_like_the_original()
    {
        using var t = new TestDb();
        var original = SampleProblemFactory.Create(seed: 3, 2027, 3, providerCount: 9, facilityCount: 3);
        Seed(t, original);

        var loaded = new ProblemLoader(t.Db).Load(2027, 3);
        Assert.Empty(loaded.Validate());

        var options = new SolverOptions(TimeLimitSeconds: 30);
        var fromOriginal = CpSatScheduler.Solve(original, options);
        var fromLoaded = CpSatScheduler.Solve(loaded, options);
        Assert.Equal(SolveStatus.Optimal, fromOriginal.Status);
        Assert.Equal(SolveStatus.Optimal, fromLoaded.Status);
        Assert.Equal(fromOriginal.ObjectiveValue, fromLoaded.ObjectiveValue);

        // The same schedule scores the same under both.
        var a = Evaluator.Evaluate(original, fromOriginal.Assignments);
        var b = Evaluator.Evaluate(loaded, fromOriginal.Assignments);
        Assert.Equal(a.TotalCost, b.TotalCost);
        Assert.Equal(a.CostByRule, b.CostByRule);
        Assert.Equal(a.Violations.Count, b.Violations.Count);
    }

    [Fact]
    public void Inactive_facility_days_need_no_coverage_and_departed_providers_are_left_out()
    {
        using var t = new TestDb();
        var stays = t.Reference.AddProvider("Stays", "STA");
        var left = t.Reference.AddProvider("Left", "LEF");
        t.Reference.SetFtePeriods(left, [new FtePeriod(left, new(2020, 1, 1), new(2021, 12, 31), 100)]);
        var f = t.Reference.AddFacility("North", "NOR", activeFrom: new(2027, 2, 15));
        t.Rules.Add(new KeepApartRule(stays, left, RuleStrength.Hard) { Id = 0 });

        var p = new ProblemLoader(t.Db).Load(2027, 2);
        Assert.Equal([stays], p.Providers.Select(x => x.Id).ToArray());
        Assert.Empty(p.AdHocRules); // the rule names a departed provider
        Assert.False(p.RequiresCoverage(f, new(2027, 2, 14)));
        Assert.True(p.RequiresCoverage(f, new(2027, 2, 15)));
    }

    [Fact]
    public void History_respects_the_history_start_setting()
    {
        using var t = new TestDb();
        var a = t.Reference.AddProvider("Alpha", "ALP");
        var f = t.Reference.AddFacility("North", "NOR");
        t.Schedules.ImportHistory([new Assignment(f, new(2026, 12, 1), a), new Assignment(f, new(2027, 1, 15), a)]);
        t.Settings.SetHistoryStartsOn(new(2027, 1, 1));

        var p = new ProblemLoader(t.Db).Load(2027, 2);
        Assert.Equal(new DateOnly(2027, 1, 1), p.HistoryStartsOn);
        Assert.Equal([new Assignment(f, new(2027, 1, 15), a)], p.History);
    }

    [Fact]
    public void Snapshot_round_trips_a_problem()
    {
        var original = SampleProblemFactory.Create(seed: 2, 2027, 5, providerCount: 10, facilityCount: 4);
        var json = ProblemSnapshot.ToJson(original);
        var restored = ProblemSnapshot.FromJson(json);
        Assert.Equal(json, ProblemSnapshot.ToJson(restored));

        // Same scores for the same (arbitrary) schedule.
        var schedule = original.Days.SelectMany(d => original.Facilities.Select((f, i) =>
            new Assignment(f.Id, d, original.Providers[(d.Day + i) % original.Providers.Count].Id))).ToList();
        Assert.Equal(Evaluator.Evaluate(original, schedule).TotalCost, Evaluator.Evaluate(restored, schedule).TotalCost);
    }

    [Fact]
    public void Solver_runs_are_recorded_with_their_inputs()
    {
        using var t = new TestDb();
        var problem = SampleProblemFactory.Create(seed: 1, 2027, 1);
        var runId = t.Runs.Record(new SolverRunRow(0, 2027, 1, Dates.Now(), 1234, "Optimal", 3688, 3688,
            """{"timeLimitSeconds":30}""", ProblemSnapshot.ToJson(problem), null, null));
        var scheduleId = t.Schedules.CreateDraft(2027, 1, []);
        t.Runs.AttachSchedule(runId, scheduleId);

        var run = t.Runs.Get(runId)!;
        Assert.Equal(scheduleId, run.ScheduleId);
        Assert.Equal(problem.Providers.Count, ProblemSnapshot.FromJson(run.InputSnapshotJson).Providers.Count);
        Assert.Equal("{}", Assert.Single(t.Runs.List(2027, 1)).InputSnapshotJson); // listing skips the snapshot
    }
}
