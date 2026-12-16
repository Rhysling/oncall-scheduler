using OnCall.Domain;

namespace OnCall.Data;

/// <summary>Builds the <see cref="ScheduleProblem"/> for one month from the database.</summary>
public sealed class ProblemLoader(Db db)
{
    /// <summary>
    /// How far back history and holidays are loaded. 12 months covers the longest balancing window (holidays)
    /// and the look-back needed by weekend and consecutive-day rules.
    /// </summary>
    public const int LookBackMonths = 12;

    public ScheduleProblem Load(int year, int month)
    {
        var reference = new ReferenceStore(db);
        var preferences = new PreferenceStore(db);
        var settings = new SettingsStore(db);

        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var lookBack = first.AddMonths(-LookBackMonths);
        var days = Enumerable.Range(0, last.Day).Select(first.AddDays).ToList();

        // Providers active at some point in the look-back window or the month (or with no FTE periods: always active).
        var fte = reference.FtePeriods();
        var fteByProvider = fte.ToLookup(p => p.ProviderId);
        var providers = reference.Providers()
            .Where(p => !fteByProvider[p.Id].Any()
                        || fteByProvider[p.Id].Any(x => x.FtePercent > 0 && x.From <= last && (x.To is null || x.To >= lookBack)))
            .Select(p => new Provider(p.Id, p.Name, p.ShortName, p.NoBalancing))
            .ToList();
        var providerIds = providers.Select(p => p.Id).ToHashSet();

        // Facilities active on some day of the month, plus the hosts of those covered with another and the weekend
        // partners of weekend-covered ones (so the links hold even in a month the other facility is closed); inactive
        // days and closures need no coverage.
        var allFacilities = reference.Facilities();
        var active = allFacilities.Where(f => days.Any(f.IsActiveOn)).ToList();
        var hosts = active.SelectMany(f => new[] { f.CoveredWithId, f.WeekendWithId, f.WeekendFallbackId }).OfType<int>().ToHashSet();
        var facilityRows = allFacilities.Where(f => active.Contains(f) || hosts.Contains(f.Id)).ToList();
        var facilityIds = facilityRows.Select(f => f.Id).ToHashSet();
        var noCoverage = facilityRows
            .SelectMany(f => days.Where(d => !f.IsActiveOn(d)).Select(d => (f.Id, d)))
            .Concat(reference.Closures(first, last).Where(c => facilityIds.Contains(c.FacilityId)).Select(c => (c.FacilityId, c.Date)))
            .ToHashSet();

        var historyStartsOn = settings.HistoryStartsOn();
        var historyFrom = historyStartsOn is { } h && h > lookBack ? h : lookBack;

        return new ScheduleProblem
        {
            Year = year,
            Month = month,
            Providers = providers,
            Facilities = facilityRows.Select(f => new Facility(f.Id, f.Name, f.Code, f.CoveredWithId, f.WeekendWithId, f.WeekendFallbackId)).ToList(),
            DatePreferences = preferences.DatePreferences(first, last)
                .Where(p => providerIds.Contains(p.ProviderId))
                .ToDictionary(p => (p.ProviderId, p.Date), p => p.Value),
            FacilityPreferences = preferences.FacilityPreferences()
                .Where(p => providerIds.Contains(p.ProviderId) && facilityIds.Contains(p.FacilityId))
                .ToDictionary(p => (p.ProviderId, p.FacilityId), p => p.Value),
            NoCoverageNeeded = noCoverage,
            FtePeriods = fte.Where(p => providerIds.Contains(p.ProviderId)).ToList(),
            Holidays = reference.Holidays(first.AddMonths(-11), last).Select(x => x.Date).ToHashSet(),
            // Each earlier month's schedule of record, or its latest draft if it has none.
            History = historyFrom < first ? new CoverageStore(db).CoverageForSolving(historyFrom, first.AddDays(-1)) : [],
            HistoryStartsOn = historyStartsOn,
            // Rules naming providers who are no longer around can't affect this month.
            AdHocRules = new RuleStore(db).All().Where(r => ProvidersOf(r).All(providerIds.Contains)).ToList(),
            Weights = settings.Weights(),
        };
    }

    private static IEnumerable<int> ProvidersOf(AdHocRule rule) => rule switch
    {
        DayOfWeekRule r => [r.ProviderId],
        KeepApartRule r => [r.ProviderA, r.ProviderB],
        RequiresRule r => [r.ProviderId, r.RequiredProviderId],
        ConsecutiveDaysRule { ProviderId: { } id } => [id],
        MonthlyLimitRule r => [r.ProviderId],
        _ => [],
    };
}
