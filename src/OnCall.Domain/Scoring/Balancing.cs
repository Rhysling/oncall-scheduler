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
/// Cost of a rule = weight × (sum of all providers' deviations + the largest deviation), in tenths of a day.
/// </summary>
public static class Balancing
{
    public const int Scale = 10;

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

    /// <summary>Fixed history counts and fair shares for each provider. Empty when nobody is active in the window.</summary>
    public static IReadOnlyList<BalanceTarget> Targets(ScheduleProblem problem, BalanceRule rule)
    {
        var start = rule.WindowStart(problem);
        var windowDays = Enumerable.Range(0, problem.LastDay.DayNumber - start.DayNumber + 1)
            .Select(start.AddDays)
            .Where(d => Matches(problem, rule.Filter, d))
            .ToList();

        var fteDays = problem.Providers.ToDictionary(p => p.Id, p => (long)windowDays.Sum(d => problem.FteOn(p.Id, d)));
        var totalFteDays = fteDays.Values.Sum();
        if (totalFteDays == 0) return [];

        var history = problem.History
            .Where(a => a.Date >= start && a.Date < problem.FirstDay && Matches(problem, rule.Filter, a.Date))
            .GroupBy(a => a.ProviderId)
            .ToDictionary(g => g.Key, g => g.Count());

        var currentToFill = problem.Days
            .Where(d => Matches(problem, rule.Filter, d))
            .Sum(d => problem.Facilities.Count(f => problem.RequiresCoverage(f.Id, d)));

        long total = problem.Providers.Sum(p => history.GetValueOrDefault(p.Id)) + currentToFill;

        return problem.Providers.Select(p => new BalanceTarget(
                p.Id,
                history.GetValueOrDefault(p.Id),
                // round(Scale × total × fteDays / totalFteDays), half away from zero, in integer arithmetic
                (int)((2 * Scale * total * fteDays[p.Id] + totalFteDays) / (2 * totalFteDays))))
            .ToList();
    }

    /// <summary>Each provider's count (history + current-month assignments on matching days) against their share.</summary>
    public static IReadOnlyList<BalanceRow> Measure(ScheduleProblem problem, BalanceRule rule, IEnumerable<Assignment> currentMonth)
    {
        var current = currentMonth
            .Where(a => problem.IsInMonth(a.Date) && Matches(problem, rule.Filter, a.Date))
            .GroupBy(a => a.ProviderId)
            .ToDictionary(g => g.Key, g => g.Count());

        return Targets(problem, rule).Select(t =>
        {
            var count = t.HistoryCount + current.GetValueOrDefault(t.ProviderId);
            return new BalanceRow(t.ProviderId, count, t.TargetTenths, Math.Abs(Scale * count - t.TargetTenths));
        }).ToList();
    }

    public static string Days(int tenths) => (tenths / (double)Scale).ToString("0.0");
}
