namespace OnCall.Domain.Samples;

/// <summary>Fake, reproducible problems for the solver spike, tests and demos.</summary>
public static class SampleProblemFactory
{
    private static readonly string[] FacilityNames = ["North", "Central", "South", "East", "West", "Lakeside", "Valley", "Harbor"];

    /// <param name="withHistory">Add 11 months of deliberately uneven history before the month.</param>
    /// <param name="withStaffChanges">
    /// Make provider 2 half-time; if there are at least facilities + 3 providers, the second-to-last joins on the
    /// 15th of the month and the last leaves after the 20th.
    /// </param>
    /// <param name="withAdHocRules">Add one of each ad hoc rule type (see <see cref="SampleRules"/>).</param>
    public static ScheduleProblem Create(int seed, int year, int month, int providerCount = 8, int facilityCount = 3,
        bool withHistory = true, bool withStaffChanges = true, bool withAdHocRules = true)
    {
        if (facilityCount > FacilityNames.Length) throw new ArgumentOutOfRangeException(nameof(facilityCount));
        if (providerCount < facilityCount) throw new ArgumentException("Need at least as many providers as facilities.");

        var rng = new Random(seed);
        var first = new DateOnly(year, month, 1);
        var providers = Enumerable.Range(1, providerCount)
            .Select(i =>
            {
                var tag = $"{(char)('A' + (i - 1) % 26)}{(i > 26 ? (i - 1) / 26 : "")}";
                return new Provider(i, $"Provider {tag}", $"P{tag}");
            })
            .ToList();
        var facilities = Enumerable.Range(1, facilityCount).Select(i => new Facility(i, FacilityNames[i - 1], FacilityNames[i - 1][..3].ToUpperInvariant())).ToList();
        var days = Enumerable.Range(0, DateTime.DaysInMonth(year, month)).Select(first.AddDays).ToList();

        // Staffing: who is active when, at what FTE.
        var fte = new List<FtePeriod>();
        if (withStaffChanges)
        {
            var longAgo = first.AddYears(-2);
            fte.Add(new FtePeriod(2, longAgo, null, 50));
            if (providerCount >= facilityCount + 3)
            {
                fte.Add(new FtePeriod(providerCount - 1, first.AddDays(14), null, 100)); // joins on the 15th
                fte.Add(new FtePeriod(providerCount, longAgo, first.AddDays(19), 100));  // leaves after the 20th
            }
        }

        // The last facility is closed on Sundays, to exercise "no coverage needed".
        bool Closed(int facilityId, DateOnly d) => facilityId == facilities[^1].Id && d.DayOfWeek == DayOfWeek.Sunday;
        var noCoverage = days.Where(d => Closed(facilities[^1].Id, d)).Select(d => (facilities[^1].Id, d)).ToHashSet();

        var problemForStaffing = new ScheduleProblem { Year = year, Month = month, Providers = providers, Facilities = facilities, FtePeriods = fte };
        bool Active(int providerId, DateOnly d) => problemForStaffing.IsActive(providerId, d);

        // Facility preferences: random 1–5, ~10% Cannot, but every provider keeps at least one facility.
        var facilityPrefs = new Dictionary<(int, int), int>();
        foreach (var p in providers)
        {
            foreach (var f in facilities)
                facilityPrefs[(p.Id, f.Id)] = rng.NextDouble() < 0.10 ? FacilityPreference.Cannot : rng.Next(FacilityPreference.Lowest, FacilityPreference.Highest + 1);
            if (facilities.All(f => facilityPrefs[(p.Id, f.Id)] == FacilityPreference.Cannot))
                facilityPrefs[(p.Id, facilities[rng.Next(facilities.Count)].Id)] = FacilityPreference.Highest;
        }

        // Date preferences on active days: a handful per provider. Must is rare and capped per day to stay feasible.
        var datePrefs = new Dictionary<(int, DateOnly), int>();
        var mustPerDay = days.ToDictionary(d => d, _ => 0);
        foreach (var p in providers)
        {
            foreach (var d in days.Where(d => Active(p.Id, d)).OrderBy(_ => rng.Next()).Take(rng.Next(3, 9)))
            {
                var value = rng.NextDouble() switch
                {
                    < 0.30 => DatePreference.Forbidden,
                    < 0.45 => DatePreference.AvoidStrongly,
                    < 0.60 => DatePreference.Avoid,
                    < 0.75 => DatePreference.Prefer,
                    < 0.92 => DatePreference.PreferStrongly,
                    _ => DatePreference.Must,
                };
                if (value == DatePreference.Must)
                {
                    if (mustPerDay[d] >= facilityCount - 1) value = DatePreference.PreferStrongly;
                    else mustPerDay[d]++;
                }
                datePrefs[(p.Id, d)] = value;
            }
        }

        // Holidays for this year and last (observed weekday), so the 12-month window always has some.
        var holidays = new[] { year - 1, year }.SelectMany(SampleHolidays).ToHashSet();

        // History: 11 months before, each facility-day filled by an active provider, skewed toward low ids.
        var history = new List<Assignment>();
        if (withHistory)
        {
            for (var d = first.AddMonths(-11); d < first; d = d.AddDays(1))
            {
                var available = providers.Where(p => Active(p.Id, d)).ToList();
                foreach (var f in facilities.Where(f => !Closed(f.Id, d)))
                {
                    if (available.Count == 0) break;
                    var pick = available[(int)(Math.Pow(rng.NextDouble(), 1.6) * available.Count)];
                    history.Add(new Assignment(f.Id, d, pick.Id));
                    available.Remove(pick);
                }
            }
        }

        return new ScheduleProblem
        {
            Year = year,
            Month = month,
            Providers = providers,
            Facilities = facilities,
            DatePreferences = datePrefs,
            FacilityPreferences = facilityPrefs,
            NoCoverageNeeded = noCoverage,
            FtePeriods = fte,
            Holidays = holidays,
            History = history,
            AdHocRules = withAdHocRules ? SampleRules(providerCount, facilityCount, withStaffChanges) : [],
        };
    }

    /// <summary>
    /// One of each ad hoc rule type: everyone at most 3 days in a row (mild); C avoids Mondays; D never works
    /// Wednesdays; A and E kept apart (strong); the provider joining mid-month only with A (mild); F at most 8 days
    /// a month (mild). Rules naming providers that don't exist are left out.
    /// </summary>
    public static IReadOnlyList<AdHocRule> SampleRules(int providerCount, int facilityCount, bool withStaffChanges)
    {
        var rules = new List<AdHocRule>
        {
            new ConsecutiveDaysRule(null, 3, RuleStrength.Mild) { Id = 1, Note = "default limit" },
            new DayOfWeekRule(3, new HashSet<DayOfWeek> { DayOfWeek.Monday }, DatePreference.Avoid) { Id = 2, Note = "clinic on Mondays" },
        };
        if (providerCount >= 4)
            rules.Add(new DayOfWeekRule(4, new HashSet<DayOfWeek> { DayOfWeek.Wednesday }, DatePreference.Forbidden) { Id = 3, Note = "teaching day" });
        if (providerCount >= 5)
            rules.Add(new KeepApartRule(1, 5, RuleStrength.Strong) { Id = 4, Note = "same practice" });
        if (withStaffChanges && providerCount >= facilityCount + 3)
            rules.Add(new RequiresRule(providerCount - 1, 1, RuleStrength.Mild) { Id = 5, Note = "new hire" });
        if (providerCount >= 6)
            rules.Add(new MonthlyLimitRule(6, null, 8, RuleStrength.Mild) { Id = 6 });
        return rules;
    }

    /// <summary>A fixed set of sample holidays, moved to the observed weekday (Sat → Fri, Sun → Mon).</summary>
    private static IEnumerable<DateOnly> SampleHolidays(int year)
    {
        DateOnly Nth(int month, DayOfWeek dow, int n)
        {
            var d = new DateOnly(year, month, 1);
            while (d.DayOfWeek != dow) d = d.AddDays(1);
            return d.AddDays(7 * (n - 1));
        }
        DateOnly LastMonday(int month)
        {
            var d = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
            while (d.DayOfWeek != DayOfWeek.Monday) d = d.AddDays(-1);
            return d;
        }
        DateOnly Observed(DateOnly d) => d.DayOfWeek switch
        {
            DayOfWeek.Saturday => d.AddDays(-1),
            DayOfWeek.Sunday => d.AddDays(1),
            _ => d,
        };

        yield return Observed(new DateOnly(year, 1, 1));
        yield return LastMonday(5);
        yield return Observed(new DateOnly(year, 7, 4));
        yield return Nth(9, DayOfWeek.Monday, 1);
        yield return Nth(11, DayOfWeek.Thursday, 4);
        yield return Observed(new DateOnly(year, 12, 25));
    }
}
