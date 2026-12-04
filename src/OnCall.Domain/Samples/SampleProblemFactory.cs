namespace OnCall.Domain.Samples;

/// <summary>Fake, reproducible problems for the solver spike, tests and demos.</summary>
public static class SampleProblemFactory
{
    private static readonly string[] FacilityNames = ["North", "Central", "South", "East", "West", "Lakeside", "Valley", "Harbor"];

    public static ScheduleProblem Create(int seed, int year, int month, int providerCount = 8, int facilityCount = 3)
    {
        if (facilityCount > FacilityNames.Length) throw new ArgumentOutOfRangeException(nameof(facilityCount));
        if (providerCount < facilityCount) throw new ArgumentException("Need at least as many providers as facilities.");

        var rng = new Random(seed);
        var providers = Enumerable.Range(1, providerCount)
            .Select(i => new Provider(i, $"Provider {(char)('A' + (i - 1) % 26)}{(i > 26 ? (i - 1) / 26 : "")}"))
            .ToList();
        var facilities = Enumerable.Range(1, facilityCount).Select(i => new Facility(i, FacilityNames[i - 1])).ToList();
        var days = Enumerable.Range(0, DateTime.DaysInMonth(year, month)).Select(i => new DateOnly(year, month, 1).AddDays(i)).ToList();

        // Facility preferences: random 1–5, ~10% Cannot, but every provider keeps at least one facility.
        var facilityPrefs = new Dictionary<(int, int), int>();
        foreach (var p in providers)
        {
            foreach (var f in facilities)
                facilityPrefs[(p.Id, f.Id)] = rng.NextDouble() < 0.10 ? FacilityPreference.Cannot : rng.Next(FacilityPreference.Lowest, FacilityPreference.Highest + 1);
            if (facilities.All(f => facilityPrefs[(p.Id, f.Id)] == FacilityPreference.Cannot))
                facilityPrefs[(p.Id, facilities[rng.Next(facilities.Count)].Id)] = FacilityPreference.Highest;
        }

        // Date preferences: a handful per provider. Must is rare and capped per day so the problem stays feasible.
        var datePrefs = new Dictionary<(int, DateOnly), int>();
        var mustPerDay = days.ToDictionary(d => d, _ => 0);
        foreach (var p in providers)
        {
            foreach (var d in days.OrderBy(_ => rng.Next()).Take(rng.Next(3, 9)))
            {
                var roll = rng.NextDouble();
                var value = roll switch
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

        // The last facility is closed on Sundays, to exercise "no coverage needed".
        var noCoverage = days.Where(d => d.DayOfWeek == DayOfWeek.Sunday)
            .Select(d => (facilities[^1].Id, d))
            .ToHashSet();

        return new ScheduleProblem
        {
            Year = year,
            Month = month,
            Providers = providers,
            Facilities = facilities,
            DatePreferences = datePrefs,
            FacilityPreferences = facilityPrefs,
            NoCoverageNeeded = noCoverage,
        };
    }
}
