using OnCall.Domain;
using OnCall.Domain.Scoring;

namespace OnCall.Domain.Tests;

/// <summary>A linked facility (L) covered with its host (H): how the Evaluator scores and checks it.</summary>
public class CoveredWithTests
{
    private const int H = 10, L = 11, Nbtp = 3;
    private static readonly DateOnly Feb1 = new(2027, 2, 1);

    private static ScheduleProblem Problem(Dictionary<(int, DateOnly), int>? datePrefs = null) => new()
    {
        Year = 2027,
        Month = 2,
        Providers = [new(1, "Alpha", "ALP"), new(2, "Bravo", "BRA"), new(Nbtp, "Nolan", "NOL", NoBalancing: true)],
        Facilities = [new(H, "Host", "HST"), new(L, "Linked", "LNK", CoveredWithId: H)],
        DatePreferences = datePrefs ?? new Dictionary<(int, DateOnly), int> { [(Nbtp, Feb1)] = DatePreference.Prefer },
    };

    /// <summary>Alpha covers both every day, except as overridden.</summary>
    private static List<Assignment> Schedule(ScheduleProblem p, params Assignment[] overrides) =>
        p.Days.SelectMany(d => new[] { new Assignment(H, d, 1), new Assignment(L, d, 1) })
            .Where(a => !overrides.Any(o => o.FacilityId == a.FacilityId && o.Date == a.Date))
            .Concat(overrides)
            .ToList();

    private static IEnumerable<string> RulesBroken(ScheduleProblem p, List<Assignment> s) =>
        Evaluator.Evaluate(p, s).Violations.Select(v => v.Rule);

    [Fact]
    public void Host_provider_covering_both_is_one_day_of_work()
    {
        var p = Problem();
        Assert.Empty(RulesBroken(p, Schedule(p)));
    }

    [Fact]
    public void Balanced_provider_at_the_linked_facility_without_the_host_breaks_the_rule()
    {
        var p = Problem();
        var broken = RulesBroken(p, Schedule(p, new Assignment(L, Feb1, 2))).ToList();
        Assert.Equal([Rules.CoveredWith], broken);
    }

    [Fact]
    public void No_balancing_provider_may_cover_the_linked_facility_alone()
    {
        var p = Problem();
        Assert.Empty(RulesBroken(p, Schedule(p, new Assignment(L, Feb1, Nbtp))));
    }

    [Fact]
    public void Two_unlinked_facilities_on_one_day_is_still_double_booking()
    {
        var p = new ScheduleProblem
        {
            Year = 2027, Month = 2, Providers = [new(1, "Alpha", "ALP")],
            Facilities = [new(H, "Host", "HST"), new(L, "Linked", "LNK")],
        };
        Assert.Contains(Rules.ProviderDoubleBooked, RulesBroken(p, Schedule(p)));
    }

    [Fact]
    public void Avoided_date_costs_once_on_a_double_day()
    {
        var p = Problem(new() { [(1, Feb1)] = DatePreference.Avoid });
        var avoided = Evaluator.Evaluate(p, Schedule(p)).Costs.Where(c => c.Rule == Rules.AvoidedDate).ToList();
        Assert.Single(avoided);
    }

    [Fact]
    public void The_linked_facility_has_no_weekend_handoffs()
    {
        var p = Problem();
        Assert.DoesNotContain(WeekendRules.HandoffPairs(p), x => x.FacilityId == L);
        Assert.Contains(WeekendRules.HandoffPairs(p), x => x.FacilityId == H);
    }

    [Theory]
    [InlineData(1, 1, null, "itself")]
    [InlineData(1, 9, null, "unknown")]
    [InlineData(1, 2, 3, "itself covered")]  // 2 is covered with 3
    [InlineData(3, 1, null, null)]           // 3 is free; 1 has nothing linked
    public void Covered_with_is_one_level(int facility, int host, int? twoCoveredWith, string? problem)
    {
        var all = new List<(int Id, int? CoveredWithId)> { (1, null), (2, twoCoveredWith), (3, null) };
        var result = ScheduleProblem.CoveredWithProblem(facility, host, all);
        if (problem is null) Assert.Null(result);
        else Assert.Contains(problem, result);
    }

    [Fact]
    public void A_host_has_one_linked_facility_and_a_linked_facility_is_no_host()
    {
        var all = new List<(int Id, int? CoveredWithId)> { (1, null), (2, 1), (3, null) };
        Assert.Contains("already covered with the same", ScheduleProblem.CoveredWithProblem(3, 1, all));
        Assert.Contains("can't be covered with one itself", ScheduleProblem.CoveredWithProblem(1, 3, all));
        Assert.Null(ScheduleProblem.CoveredWithProblem(2, 1, all)); // its own current link
    }
}
