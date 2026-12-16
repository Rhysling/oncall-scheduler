namespace OnCall.Domain.Scoring;

public enum DayFilter { AllDays, WeekendDays, Holidays }

/// <summary>
/// One balancing rule: count each provider's assignments on matching days over a window of months ending with
/// the month being scheduled, and compare with their FTE-scaled fair share.
/// </summary>
public sealed record BalanceRule(string Name, string What, int WindowMonths, DayFilter Filter, int Weight)
{
    /// <summary>Start of the window: WindowMonths back, but never before history starts or after the month itself.</summary>
    public DateOnly WindowStart(ScheduleProblem problem)
    {
        var nominal = problem.FirstDay.AddMonths(-(WindowMonths - 1));
        var historyStart = problem.HistoryStart > problem.FirstDay ? problem.FirstDay : problem.HistoryStart;
        return nominal > historyStart ? nominal : historyStart;
    }

    public string WindowLabel(ScheduleProblem problem) => WindowStart(problem) is var start && start == problem.FirstDay
        ? problem.FirstDay.ToString("MMM yyyy")
        : $"{start:MMM yyyy}–{problem.FirstDay:MMM yyyy}";
}

/// <summary>A provider's fixed inputs for one rule: assignments already in history, and fair share in tenths of a day.</summary>
public sealed record BalanceTarget(int ProviderId, int HistoryCount, int TargetTenths);

/// <summary>A provider's measured position for one rule.</summary>
public sealed record BalanceRow(int ProviderId, int Count, int TargetTenths, int DeviationTenths);

/// <summary>
/// Fair-share balancing, shared by the Evaluator and the solver.
///
/// Every facility-day needing coverage gets exactly one provider, so the number of assignments to share out in a
/// window is fixed: history in the window plus the current month's facility-days needing coverage (on matching days).
/// Each provider's share is that total × their FTE-days in the window ÷ everyone's FTE-days, where FTE-days sums
/// the provider's FTE % over the matching days. That one formula handles part-time, FTE changes, and providers
/// joining or leaving. Shares are kept in tenths of a day so they stay integers.
///
/// No-balancing providers (NBTPs) are left out: they have no share, their history doesn't count, and the slots
/// they cover this month are taken out of the total. The solver places them first, so by the time it balances
/// the rest, that total is fixed again.
///
/// Departing providers (<see cref="ScheduleProblem.IsDeparting"/>) are left out of the share and the deviations
/// too: their history in the window is not counted and they get no target. The slots they still cover this month
/// are not taken out of the total, so the remaining providers' shares are their fair share of the whole month as
/// if the departing provider weren't there; because a departing provider carries no deviation cost either way,
/// the solver simply has no reason to prefer or avoid giving them days.
///
/// Linked facilities (<see cref="Facility.CoveredWithId"/>) are left out altogether, in history too: a balanced
/// provider covers one only together with its host, so a day covering both counts once, through the host.
/// A weekend-covered facility (<see cref="Facility.WeekendWithId"/>) is left out on the weekend days it is paired
/// with another facility (<see cref="ScheduleProblem.WeekendCoverOn"/>), which again counts once, through the
/// other one; on its other days it counts like any facility. Which days are paired depends only on where the
/// no-balancing providers are, so the total stays fixed once they are placed. In history, an assignment there
/// counts unless the same provider covered a partner facility that day (<see cref="ScheduleProblem.CountsAsOwnDay"/>).
///
/// Cost of a rule = weight × (sum of all balanced providers' deviations + the largest deviation), in tenths of a day.
/// The largest is taken over providers active this month only (<see cref="CountsForLargest"/>): a provider away this
/// month but returning later is still balanced, yet has a deviation from history that nothing this month can change,
/// and as the largest it would take the extra push away from the providers working now. (A provider gone for good is
/// not balanced at all — see <see cref="ScheduleProblem.IsDeparting"/>.)
/// </summary>
public static class Balancing
{
    public const int Scale = 10;

    /// <summary>Whether a provider's deviation can be the largest one: they are active on some day of the month.</summary>
    public static bool CountsForLargest(ScheduleProblem problem, int providerId) =>
        problem.Days.Any(d => problem.IsActive(providerId, d));

    public static IReadOnlyList<BalanceRule> ActiveRules(ScheduleProblem problem)
    {
        var w = problem.Weights;
        BalanceRule[] all =
        [
            new(Rules.BalanceTotalMonth, "total days", 1, DayFilter.AllDays, w.BalanceTotalMonth),
            new(Rules.BalanceTotalRolling, "total days", 3, DayFilter.AllDays, w.BalanceTotalRolling),
            new(Rules.BalanceWeekendRolling, "weekend days", 3, DayFilter.WeekendDays, w.BalanceWeekendRolling),
            new(Rules.BalanceHolidayRolling, "holidays", 12, DayFilter.Holidays, w.BalanceHolidayRolling),
        ];
        return all.Where(r => r.Weight > 0).ToList();
    }

    public static bool Matches(ScheduleProblem problem, DayFilter filter, DateOnly date) => filter switch
    {
        DayFilter.AllDays => true,
        DayFilter.WeekendDays => CalendarRules.IsWeekend(date),
        DayFilter.Holidays => problem.Holidays.Contains(date),
        _ => throw new ArgumentOutOfRangeException(nameof(filter)),
    };

    /// <summary>
    /// Fixed history counts and fair shares for each balanced provider (no-balancing providers are left out).
    /// Empty when no balanced provider is active in the window. <paramref name="currentMonth"/> is the month's
    /// schedule, read only for the slots no-balancing providers cover: those are taken out of the total to share.
    /// </summary>
    public static IReadOnlyList<BalanceTarget> Targets(ScheduleProblem problem, BalanceRule rule, IEnumerable<Assignment> currentMonth)
    {
        var start = rule.WindowStart(problem);
        var windowDays = Enumerable.Range(0, problem.LastDay.DayNumber - start.DayNumber + 1)
            .Select(start.AddDays)
            .Where(d => Matches(problem, rule.Filter, d))
            .ToList();

        var balanced = problem.BalancedProviders.Where(p => !problem.IsDeparting(p.Id)).ToList();
        var fteDays = balanced.ToDictionary(p => p.Id, p => (long)windowDays.Sum(d => problem.FteOn(p.Id, d)));
        var totalFteDays = fteDays.Values.Sum();
        if (totalFteDays == 0) return [];

        // History by no-balancing providers (and by providers no longer loaded) is not counted.
        var history = CountedHistory(problem)
            .Where(a => a.Date >= start && Matches(problem, rule.Filter, a.Date))
            .GroupBy(a => a.ProviderId)
            .ToDictionary(g => g.Key, g => g.Count());

        var schedule = currentMonth as IReadOnlyCollection<Assignment> ?? currentMonth.ToList();
        var cover = problem.WeekendCoverFor(schedule);
        var currentToFill = problem.Days
            .Where(d => Matches(problem, rule.Filter, d))
            .Sum(d => problem.Facilities.Count(f => problem.IsBalancedSlot(f.Id, d, cover)));
        var coveredByNoBalancing = schedule
            .Where(a => problem.IsNoBalancing(a.ProviderId) && problem.IsInMonth(a.Date)
                        && Matches(problem, rule.Filter, a.Date) && problem.IsBalancedSlot(a.FacilityId, a.Date, cover))
            .Select(a => (a.FacilityId, a.Date))
            .Distinct()
            .Count();

        long total = balanced.Sum(p => history.GetValueOrDefault(p.Id)) + currentToFill - coveredByNoBalancing;

        return balanced.Select(p => new BalanceTarget(
                p.Id,
                history.GetValueOrDefault(p.Id),
                // round(Scale × total × fteDays / totalFteDays), half away from zero, in integer arithmetic
                (int)((2 * Scale * total * fteDays[p.Id] + totalFteDays) / (2 * totalFteDays))))
            .ToList();
    }

    /// <summary>Each provider's count (history + current-month assignments on matching days) against their share.</summary>
    public static IReadOnlyList<BalanceRow> Measure(ScheduleProblem problem, BalanceRule rule, IEnumerable<Assignment> currentMonth)
    {
        var schedule = currentMonth as IReadOnlyCollection<Assignment> ?? currentMonth.ToList();
        var current = CountedDays(problem, schedule.Where(a => problem.IsInMonth(a.Date)))
            .Where(a => Matches(problem, rule.Filter, a.Date))
            .GroupBy(a => a.ProviderId)
            .ToDictionary(g => g.Key, g => g.Count());

        return Targets(problem, rule, schedule).Select(t =>
        {
            var count = t.HistoryCount + current.GetValueOrDefault(t.ProviderId);
            return new BalanceRow(t.ProviderId, count, t.TargetTenths, Math.Abs(Scale * count - t.TargetTenths));
        }).ToList();
    }

    /// <summary>
    /// The assignments that count as a day of work: not at a linked facility, and not at a weekend-covered facility
    /// covered together with a partner facility by the same provider (that day counts through the partner).
    /// </summary>
    public static IEnumerable<Assignment> CountedDays(ScheduleProblem problem, IEnumerable<Assignment> assignments)
    {
        var list = assignments as IReadOnlyCollection<Assignment> ?? assignments.ToList();
        var byProviderDay = list.ToLookup(a => (a.ProviderId, a.Date), a => a.FacilityId);
        return list.Where(a => !problem.IsLinked(a.FacilityId)
                               && (!problem.IsWeekendCovered(a.FacilityId)
                                   || problem.CountsAsOwnDay(a.FacilityId, a.Date, byProviderDay[(a.ProviderId, a.Date)].ToList())));
    }

    private static IEnumerable<Assignment> CountedHistory(ScheduleProblem problem) =>
        CountedDays(problem, problem.History.Where(a => a.Date < problem.FirstDay));

    public static string Days(int tenths) => (tenths / (double)Scale).ToString("0.0");
}
