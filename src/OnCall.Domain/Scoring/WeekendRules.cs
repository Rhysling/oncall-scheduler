namespace OnCall.Domain.Scoring;

/// <summary>A Friday–Saturday–Sunday weekend, identified by its Friday.</summary>
public sealed record Weekend(DateOnly Friday)
{
    public DateOnly Saturday => Friday.AddDays(1);
    public DateOnly Sunday => Friday.AddDays(2);
    public IReadOnlyList<DateOnly> Days => [Friday, Saturday, Sunday];
    public string Label => Friday.Month == Sunday.Month
        ? $"{Friday:MMM d}–{Sunday:%d}"
        : $"{Friday:MMM d}–{Sunday:MMM d}";
}

/// <summary>Consecutive weekend days at one facility whose providers should match.</summary>
public sealed record HandoffPair(int FacilityId, Weekend Weekend, DateOnly From, DateOnly To);

/// <summary>A whole weekend at one facility; the same provider on Friday and Sunday but not Saturday is penalized.</summary>
public sealed record SplitTriple(int FacilityId, Weekend Weekend);

/// <summary>Two consecutive weekends; a provider working any day of both is penalized.</summary>
public sealed record BackToBackPair(Weekend First, Weekend Second);

/// <summary>
/// Which weekend pairs are scored for a month, shared by the Evaluator and the solver.
///
/// Only known days count: days in this month, and history days on or after history start. Days in later months
/// are not scheduled yet, so they are ignored; the next month's run sees this month as history and continues
/// the weekend from there. A pair is scored only if it involves at least one day of this month.
/// </summary>
public static class WeekendRules
{
    /// <summary>Weekends with at least one day in the month, plus the weekend before the first of them.</summary>
    public static IReadOnlyList<Weekend> WeekendsAround(ScheduleProblem problem)
    {
        var friday = problem.FirstDay.AddDays(-2);
        while (friday.DayOfWeek != DayOfWeek.Friday) friday = friday.AddDays(1);
        // friday is now the first Friday whose weekend touches the month
        var list = new List<Weekend> { new(friday.AddDays(-7)) };
        for (; friday <= problem.LastDay; friday = friday.AddDays(7)) list.Add(new Weekend(friday));
        return list;
    }

    public static IReadOnlyList<HandoffPair> HandoffPairs(ScheduleProblem problem)
    {
        var pairs = new List<HandoffPair>();
        foreach (var w in WeekendsAround(problem).Where(w => w.Days.Any(problem.IsInMonth)))
        foreach (var f in problem.Facilities.Where(f => !FollowsAnother(problem, f.Id)))
        foreach (var (a, b) in new[] { (w.Friday, w.Saturday), (w.Saturday, w.Sunday) })
        {
            if (!problem.IsKnownDay(a) || !problem.IsKnownDay(b)) continue;
            if (!problem.IsInMonth(a) && !problem.IsInMonth(b)) continue;
            if (!problem.RequiresCoverage(f.Id, a) || !problem.RequiresCoverage(f.Id, b)) continue;
            if (!problem.IsInMonth(a) && problem.HistoryProviderAt(f.Id, a) is null) continue; // no record to continue from
            pairs.Add(new HandoffPair(f.Id, w, a, b));
        }
        return pairs;
    }

    /// <summary>
    /// Weekends whose three days are all known and need coverage at the facility, with at least one day in this
    /// month and a history record for each earlier day.
    /// </summary>
    public static IReadOnlyList<SplitTriple> SplitTriples(ScheduleProblem problem)
    {
        var triples = new List<SplitTriple>();
        foreach (var w in WeekendsAround(problem).Where(w => w.Days.Any(problem.IsInMonth)))
        foreach (var f in problem.Facilities.Where(f => !FollowsAnother(problem, f.Id)))
        {
            if (!w.Days.All(d => problem.IsKnownDay(d) && problem.RequiresCoverage(f.Id, d))) continue;
            if (w.Days.Any(d => !problem.IsInMonth(d) && problem.HistoryProviderAt(f.Id, d) is null)) continue;
            triples.Add(new SplitTriple(f.Id, w));
        }
        return triples;
    }

    public static IReadOnlyList<BackToBackPair> BackToBackPairs(ScheduleProblem problem)
    {
        var weekends = WeekendsAround(problem);
        var pairs = new List<BackToBackPair>();
        for (var i = 1; i < weekends.Count; i++)
        {
            var (first, second) = (weekends[i - 1], weekends[i]);
            if (!first.Days.Concat(second.Days).Any(problem.IsInMonth)) continue;
            if (!first.Days.Any(problem.IsKnownDay) || !second.Days.Any(problem.IsKnownDay)) continue;
            pairs.Add(new BackToBackPair(first, second));
        }
        return pairs;
    }

    /// <summary>
    /// Facilities with no weekend handoffs or split weekends scored: a linked facility follows its host, and a
    /// weekend-covered facility follows its weekend partners (or the no-balancing providers' placements).
    /// </summary>
    public static bool FollowsAnother(ScheduleProblem problem, int facilityId) =>
        problem.IsLinked(facilityId) || problem.IsWeekendCovered(facilityId);

    /// <summary>Known days of a weekend that fall in this month (the ones the solver decides).</summary>
    public static IEnumerable<DateOnly> CurrentDays(ScheduleProblem problem, Weekend w) => w.Days.Where(problem.IsInMonth);

    /// <summary>Whether the provider worked any known history day of the weekend.</summary>
    public static bool WorkedInHistory(ScheduleProblem problem, int providerId, Weekend w) =>
        w.Days.Any(d => d < problem.FirstDay && problem.IsKnownDay(d) && problem.WorkedInHistory(providerId, d));
}
