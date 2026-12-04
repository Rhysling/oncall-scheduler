namespace OnCall.Domain;

/// <summary>Everything needed to generate or score one calendar month.</summary>
public sealed class ScheduleProblem
{
    public required int Year { get; init; }
    public required int Month { get; init; }
    public required IReadOnlyList<Provider> Providers { get; init; }
    public required IReadOnlyList<Facility> Facilities { get; init; }

    /// <summary>Missing entries are <see cref="DatePreference.Neutral"/>.</summary>
    public IReadOnlyDictionary<(int ProviderId, DateOnly Date), int> DatePreferences { get; init; } =
        new Dictionary<(int, DateOnly), int>();

    /// <summary>Missing entries are <see cref="FacilityPreference.Default"/>.</summary>
    public IReadOnlyDictionary<(int ProviderId, int FacilityId), int> FacilityPreferences { get; init; } =
        new Dictionary<(int, int), int>();

    /// <summary>Facility-days that need no coverage (facility closed or not on call that date).</summary>
    public IReadOnlySet<(int FacilityId, DateOnly Date)> NoCoverageNeeded { get; init; } =
        new HashSet<(int, DateOnly)>();

    public ScoringWeights Weights { get; init; } = ScoringWeights.Default;

    public DateOnly FirstDay => new(Year, Month, 1);

    public IEnumerable<DateOnly> Days =>
        Enumerable.Range(0, DateTime.DaysInMonth(Year, Month)).Select(i => FirstDay.AddDays(i));

    public bool IsInMonth(DateOnly date) => date.Year == Year && date.Month == Month;

    public int DatePreferenceOf(int providerId, DateOnly date) =>
        DatePreferences.TryGetValue((providerId, date), out var v) ? v : DatePreference.Neutral;

    public int FacilityPreferenceOf(int providerId, int facilityId) =>
        FacilityPreferences.TryGetValue((providerId, facilityId), out var v) ? v : FacilityPreference.Default;

    public bool RequiresCoverage(int facilityId, DateOnly date) => !NoCoverageNeeded.Contains((facilityId, date));

    /// <summary>Hard eligibility: not Forbidden on the date and not Cannot at the facility.</summary>
    public bool IsEligible(int providerId, int facilityId, DateOnly date) =>
        DatePreferenceOf(providerId, date) != DatePreference.Forbidden
        && FacilityPreferenceOf(providerId, facilityId) != FacilityPreference.Cannot;

    /// <summary>Input errors (bad values, unknown ids). Empty when the problem is well formed.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (Month is < 1 or > 12) errors.Add($"Month {Month} is out of range.");
        var providerIds = Providers.Select(p => p.Id).ToHashSet();
        var facilityIds = Facilities.Select(f => f.Id).ToHashSet();
        if (providerIds.Count != Providers.Count) errors.Add("Duplicate provider ids.");
        if (facilityIds.Count != Facilities.Count) errors.Add("Duplicate facility ids.");

        foreach (var ((p, d), v) in DatePreferences)
        {
            if (!providerIds.Contains(p)) errors.Add($"Date preference for unknown provider {p}.");
            if (!DatePreference.IsValid(v)) errors.Add($"Date preference {v} for provider {p} on {d} is out of range.");
        }
        foreach (var ((p, f), v) in FacilityPreferences)
        {
            if (!providerIds.Contains(p)) errors.Add($"Facility preference for unknown provider {p}.");
            if (!facilityIds.Contains(f)) errors.Add($"Facility preference for unknown facility {f}.");
            if (!FacilityPreference.IsValid(v)) errors.Add($"Facility preference {v} for provider {p} at facility {f} is out of range.");
        }
        foreach (var (f, _) in NoCoverageNeeded)
            if (!facilityIds.Contains(f)) errors.Add($"No-coverage date for unknown facility {f}.");
        return errors;
    }
}
