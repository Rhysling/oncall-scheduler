namespace OnCall.Domain.Scoring;

/// <summary>One concrete thing to check for an ad hoc rule in the month being scheduled.</summary>
public abstract record AdHocCheck(AdHocRule Rule, RuleStrength Strength);

/// <summary>Keep apart: broken if both providers work <see cref="Date"/>.</summary>
public sealed record BothWorkCheck(KeepApartRule Apart, DateOnly Date) : AdHocCheck(Apart, Apart.Strength);

/// <summary>Requires: broken if the provider works <see cref="Date"/> and the required provider doesn't.</summary>
public sealed record WorksWithoutCheck(RequiresRule Requires, DateOnly Date) : AdHocCheck(Requires, Requires.Strength);

/// <summary>
/// One window of MaxDays + 1 consecutive days ending in this month. Broken (one day too many) if the provider
/// works every day of it. History days in the window were all worked (otherwise the window can't be broken
/// and isn't listed); <see cref="HistoryWorked"/> counts them and <see cref="CurrentDays"/> are the rest.
/// </summary>
public sealed record ConsecutiveCheck(ConsecutiveDaysRule Consecutive, int ProviderId, DateOnly Start, DateOnly End,
    IReadOnlyList<DateOnly> CurrentDays, int HistoryWorked) : AdHocCheck(Consecutive, Consecutive.Strength);

/// <summary>Monthly limit: days outside [MinDays, MaxDays] in this month.</summary>
public sealed record MonthlyCountCheck(MonthlyLimitRule Limit) : AdHocCheck(Limit, Limit.Strength);

/// <summary>
/// Expands ad hoc rules into concrete checks for one month. The Evaluator and the solver both consume this list,
/// so they agree on what is checked. Day-of-week rules are not here: they act through
/// <see cref="ScheduleProblem.DatePreferenceOf"/>.
///
/// No-balancing providers (NBTPs) are never placed where a rule is against it, so for them some soft rules become
/// Hard: their consecutive-day limits and monthly maximums, and keep-apart and requires rules between two NBTPs.
/// Keep-apart and requires rules between an NBTP and a balanced provider, and monthly minimums, keep their strength.
/// </summary>
public static class AdHocChecks
{
    public static IReadOnlyList<AdHocCheck> For(ScheduleProblem problem)
    {
        var days = problem.Days.ToList();
        var checks = new List<AdHocCheck>();
        bool OnDay(IReadOnlySet<DayOfWeek>? filter, DateOnly d) => filter is null || filter.Contains(d.DayOfWeek);
        bool TouchesMonth(AdHocRule r) => days.Any(r.AppliesOn);
        bool Nbtp(int providerId) => problem.IsNoBalancing(providerId);

        foreach (var rule in problem.AdHocRules)
        {
            switch (rule)
            {
                case KeepApartRule r:
                    if (Nbtp(r.ProviderA) && Nbtp(r.ProviderB)) r = r with { Strength = RuleStrength.Hard };
                    checks.AddRange(days.Where(d => r.AppliesOn(d) && OnDay(r.Days, d)).Select(d => new BothWorkCheck(r, d)));
                    break;
                case RequiresRule r:
                    if (Nbtp(r.ProviderId) && Nbtp(r.RequiredProviderId)) r = r with { Strength = RuleStrength.Hard };
                    checks.AddRange(days.Where(d => r.AppliesOn(d) && OnDay(r.Days, d)).Select(d => new WorksWithoutCheck(r, d)));
                    break;
                case MonthlyLimitRule r when TouchesMonth(r):
                    if (Nbtp(r.ProviderId) && r.MaxDays is not null && r.Strength != RuleStrength.Hard)
                    {
                        // The maximum becomes Hard; a minimum stays a separate check at the rule's own strength.
                        checks.Add(new MonthlyCountCheck(r with { MinDays = null, Strength = RuleStrength.Hard }));
                        if (r.MinDays is not null) checks.Add(new MonthlyCountCheck(r with { MaxDays = null }));
                    }
                    else checks.Add(new MonthlyCountCheck(r));
                    break;
            }
        }

        // Consecutive days: a provider's own rules replace the everyone rules.
        var consecutive = problem.AdHocRules.OfType<ConsecutiveDaysRule>().Where(TouchesMonth).ToList();
        foreach (var p in problem.Providers)
        {
            var own = consecutive.Where(r => r.ProviderId == p.Id).ToList();
            var applied = (own.Count > 0 ? own : consecutive.Where(r => r.ProviderId is null))
                .Select(r => Nbtp(p.Id) ? r with { Strength = RuleStrength.Hard } : r);
            foreach (var rule in applied)
            foreach (var end in days.Where(rule.AppliesOn))
            {
                var start = end.AddDays(-rule.MaxDays);
                var window = Enumerable.Range(0, rule.MaxDays + 1).Select(start.AddDays).ToList();
                var past = window.Where(d => d < problem.FirstDay).ToList();
                // Every history day in the window must be known and worked, or the window can't be broken.
                if (!past.All(d => problem.IsKnownDay(d) && problem.WorkedInHistory(p.Id, d))) continue;
                checks.Add(new ConsecutiveCheck(rule, p.Id, start, end, window.Where(problem.IsInMonth).ToList(), past.Count));
            }
        }
        return checks;
    }

    /// <summary>Cost of one occurrence (or one day outside a monthly range) of a soft rule.</summary>
    public static int UnitCost(ScheduleProblem problem, AdHocCheck check) => (int)check.Strength * problem.Weights.AdHocRule;

    public static string RuleName(AdHocCheck check) => check switch
    {
        BothWorkCheck => Rules.KeepApart,
        WorksWithoutCheck => Rules.Requires,
        ConsecutiveCheck => Rules.ConsecutiveDays,
        MonthlyCountCheck => Rules.MonthlyLimit,
        _ => throw new ArgumentOutOfRangeException(nameof(check)),
    };
}
