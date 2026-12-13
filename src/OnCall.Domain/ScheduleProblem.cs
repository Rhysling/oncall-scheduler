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

    /// <summary>FTE and active dates. Providers with no periods are 100% and always active.</summary>
    public IReadOnlyList<FtePeriod> FtePeriods { get; init; } = [];

    /// <summary>Observed holiday dates (Monday–Friday), including past ones within the 12-month balancing window.</summary>
    public IReadOnlySet<DateOnly> Holidays { get; init; } = new HashSet<DateOnly>();

    /// <summary>
    /// Fixed assignments from earlier months: each month's schedule of record (history or published), or, for a
    /// month with none, its latest draft.
    /// Used only for balancing. Assignments by providers not in <see cref="Providers"/> are ignored.
    /// </summary>
    public IReadOnlyList<Assignment> History { get; init; } = [];

    /// <summary>
    /// First date from which <see cref="History"/> is complete. Balancing windows never start before it, so
    /// months before record-keeping began don't count as months in which nobody worked. When not set: the first
    /// day of the month of the earliest history assignment, or the month being scheduled if there is no history.
    /// </summary>
    public DateOnly? HistoryStartsOn { get; init; }

    public DateOnly HistoryStart
    {
        get
        {
            if (HistoryStartsOn is { } explicitStart) return explicitStart;
            if (History.Count == 0) return FirstDay;
            var earliest = History.Min(a => a.Date);
            return new DateOnly(earliest.Year, earliest.Month, 1);
        }
    }

    /// <summary>Administrator-defined rules (day-of-week, keep apart, requires, consecutive days, monthly limits).</summary>
    public IReadOnlyList<AdHocRule> AdHocRules { get; init; } = [];

    public ScoringWeights Weights { get; init; } = ScoringWeights.Default;

    /// <summary>
    /// Assignments the solver must keep (pinned slots of a draft being re-solved). The Evaluator does not score
    /// pins, but reads them for one rule: a pinned no-balancing provider's slot is allowed (<see cref="IsNoBalancingAllowed"/>).
    /// </summary>
    public IReadOnlyList<Assignment> Pins { get; init; } = [];

    /// <summary>A copy of this problem with the given pins. (Explicit copy: the lookup caches below are not shared.)</summary>
    public ScheduleProblem WithPins(IReadOnlyList<Assignment> pins) => new()
    {
        Year = Year, Month = Month, Providers = Providers, Facilities = Facilities,
        DatePreferences = DatePreferences, FacilityPreferences = FacilityPreferences, NoCoverageNeeded = NoCoverageNeeded,
        FtePeriods = FtePeriods, Holidays = Holidays, History = History, HistoryStartsOn = HistoryStartsOn,
        AdHocRules = AdHocRules, Weights = Weights, Pins = pins,
    };

    private ILookup<int, FtePeriod>? _fteByProvider;
    private readonly Dictionary<(int, DateOnly), DayOfWeekRule?> _weeklyRuleCache = new();
    private Dictionary<(int FacilityId, DateOnly Date), int>? _historyByFacilityDay;
    private HashSet<(int ProviderId, DateOnly Date)>? _historyByProviderDay;

    /// <summary>Provider who covered a facility on a history date, if recorded.</summary>
    public int? HistoryProviderAt(int facilityId, DateOnly date)
    {
        _historyByFacilityDay ??= History
            .GroupBy(a => (a.FacilityId, a.Date))
            .ToDictionary(g => g.Key, g => g.First().ProviderId);
        return _historyByFacilityDay.TryGetValue((facilityId, date), out var p) ? p : null;
    }

    public bool WorkedInHistory(int providerId, DateOnly date)
    {
        _historyByProviderDay ??= History.Select(a => (a.ProviderId, a.Date)).ToHashSet();
        return _historyByProviderDay.Contains((providerId, date));
    }

    /// <summary>A date is known if it is in this month, or in history on or after <see cref="HistoryStart"/>.</summary>
    public bool IsKnownDay(DateOnly date) => IsInMonth(date) || (date < FirstDay && date >= HistoryStart);

    public DateOnly FirstDay => new(Year, Month, 1);

    public DateOnly LastDay => FirstDay.AddMonths(1).AddDays(-1);

    /// <summary>FTE percentage on a date: 100 with no periods defined, 0 when outside every period.</summary>
    public int FteOn(int providerId, DateOnly date)
    {
        _fteByProvider ??= FtePeriods.ToLookup(x => x.ProviderId);
        var periods = _fteByProvider[providerId];
        if (!periods.Any()) return 100;
        foreach (var period in periods)
            if (period.Covers(date)) return period.FtePercent;
        return 0;
    }

    public bool IsActive(int providerId, DateOnly date) => FteOn(providerId, date) > 0;

    public IEnumerable<DateOnly> Days =>
        Enumerable.Range(0, DateTime.DaysInMonth(Year, Month)).Select(i => FirstDay.AddDays(i));

    public bool IsInMonth(DateOnly date) => date.Year == Year && date.Month == Month;

    /// <summary>
    /// The effective date preference: an entry for the specific date if there is one, otherwise the matching
    /// day-of-week rule, otherwise Neutral.
    /// </summary>
    public int DatePreferenceOf(int providerId, DateOnly date) =>
        DatePreferences.TryGetValue((providerId, date), out var v) ? v
        : WeeklyRuleFor(providerId, date)?.Preference ?? DatePreference.Neutral;

    /// <summary>
    /// The day-of-week rule behind a date preference, or null when the date has its own entry or no rule matches.
    /// If several rules match, the strongest wins; at equal strength the negative one (Forbidden beats Must, but
    /// <see cref="Validate"/> reports that combination as an error).
    /// </summary>
    public DayOfWeekRule? WeeklyRuleFor(int providerId, DateOnly date)
    {
        if (DatePreferences.ContainsKey((providerId, date))) return null;
        if (_weeklyRuleCache.TryGetValue((providerId, date), out var cached)) return cached;
        var rule = MatchingWeeklyRules(providerId, date)
            .OrderByDescending(r => Math.Abs(r.Preference)).ThenBy(r => r.Preference)
            .FirstOrDefault();
        _weeklyRuleCache[(providerId, date)] = rule;
        return rule;
    }

    private IEnumerable<DayOfWeekRule> MatchingWeeklyRules(int providerId, DateOnly date) =>
        AdHocRules.OfType<DayOfWeekRule>()
            .Where(r => r.ProviderId == providerId && r.Days.Contains(date.DayOfWeek) && r.AppliesOn(date));

    public int FacilityPreferenceOf(int providerId, int facilityId) =>
        FacilityPreferences.TryGetValue((providerId, facilityId), out var v) ? v : FacilityPreference.Default;

    public bool RequiresCoverage(int facilityId, DateOnly date) => !NoCoverageNeeded.Contains((facilityId, date));

    /// <summary>
    /// Hard eligibility: active on the date, not Forbidden on the date, and not Cannot at the facility. A no-balancing
    /// provider must also pass <see cref="IsNoBalancingAllowed"/>.
    /// </summary>
    public bool IsEligible(int providerId, int facilityId, DateOnly date) =>
        IsActive(providerId, date)
        && DatePreferenceOf(providerId, date) != DatePreference.Forbidden
        && FacilityPreferenceOf(providerId, facilityId) != FacilityPreference.Cannot
        && IsNoBalancingAllowed(providerId, facilityId, date);

    private HashSet<(int ProviderId, int FacilityId, DateOnly Date)>? _pinned;

    public bool IsPinned(int providerId, int facilityId, DateOnly date)
    {
        _pinned ??= Pins.Select(p => (p.ProviderId, p.FacilityId, p.Date)).ToHashSet();
        return _pinned.Contains((providerId, facilityId, date));
    }

    /// <summary>
    /// The no-balancing rule for one slot (true for balanced providers). A no-balancing provider may cover an
    /// <see cref="IsAffirmative"/> slot, or a slot they are pinned to, whatever the date preference, as long as
    /// the facility preference is not negative (2, 1 or Cannot). Placing them by hand pins the slot, so a hand
    /// edit turns the slot into a requirement. A Forbidden date remains a separate hard rule.
    /// </summary>
    public bool IsNoBalancingAllowed(int providerId, int facilityId, DateOnly date) =>
        !IsNoBalancing(providerId)
        || IsAffirmative(providerId, facilityId, date)
        || (IsPinned(providerId, facilityId, date) && FacilityPreferenceOf(providerId, facilityId) >= FacilityPreference.Default);

    private HashSet<int>? _noBalancing;

    /// <summary>True for a no-balancing provider (NBTP): see <see cref="Provider.NoBalancing"/>.</summary>
    public bool IsNoBalancing(int providerId)
    {
        _noBalancing ??= Providers.Where(p => p.NoBalancing).Select(p => p.Id).ToHashSet();
        return _noBalancing.Contains(providerId);
    }

    // ---- Linked facilities ("covered with") ----
    //
    // A linked facility L is covered with its host H (Facility.CoveredWithId). On each day L needs coverage it is
    // covered either by a no-balancing provider on their own, or else by the provider covering H, who then covers
    // both. A balanced provider never covers L without H. A provider's facilities on one day are one facility, or a
    // host and its linked facility together (IsOneDayOfWork); such a day counts once wherever days are counted, and
    // the linked facility is left out of balancing and weekend handoffs (it follows its host, or the no-balancing
    // provider's placements).

    private Dictionary<int, int>? _hostOf;
    private Dictionary<int, int>? _linkedOf;

    /// <summary>The host of a linked facility (the facility it is covered with), or null.</summary>
    public int? HostOf(int facilityId)
    {
        _hostOf ??= Facilities.Where(f => f.CoveredWithId is not null).ToDictionary(f => f.Id, f => f.CoveredWithId!.Value);
        return _hostOf.TryGetValue(facilityId, out var h) ? h : null;
    }

    /// <summary>The facility covered with this host, or null (a host has at most one).</summary>
    public int? LinkedOf(int hostId)
    {
        _linkedOf ??= Facilities.Where(f => f.CoveredWithId is not null)
            .GroupBy(f => f.CoveredWithId!.Value).ToDictionary(g => g.Key, g => g.First().Id);
        return _linkedOf.TryGetValue(hostId, out var l) ? l : null;
    }

    public bool IsLinked(int facilityId) => HostOf(facilityId) is not null;

    /// <summary>
    /// The one-facility-a-day rule: a provider covers one facility, or a host and its linked facility together.
    /// </summary>
    public bool IsOneDayOfWork(IReadOnlyCollection<int> facilityIds) => facilityIds.Count switch
    {
        <= 1 => true,
        2 => facilityIds.Any(f => HostOf(f) is { } h && facilityIds.Contains(h)),
        _ => false,
    };

    /// <summary>
    /// Whether an assignment counts toward the provider's day: false for a linked facility covered together with
    /// its host by the same provider (the host assignment carries the day). <paramref name="facilitiesThatDay"/>
    /// are all of the provider's facilities on the assignment's date.
    /// </summary>
    public bool CountsAsOwnDay(int facilityId, IReadOnlyCollection<int> facilitiesThatDay) =>
        HostOf(facilityId) is not { } h || !facilitiesThatDay.Contains(h);

    /// <summary>Providers that balancing rules apply to: everyone except no-balancing providers.</summary>
    public IEnumerable<Provider> BalancedProviders => Providers.Where(p => !p.NoBalancing);

    /// <summary>
    /// A departing provider: their FTE stops during or before this month and no period reaches the month after it,
    /// so as far as this month can see they are leaving for good. They are left out of balancing (see
    /// <see cref="Scoring.Balancing"/>): there is no point sharing days fairly with someone who is going, and a
    /// surplus they built up in the window before leaving can no longer be worked off, so counting it only inflates
    /// the score and distorts the balance among the providers who remain. Not departing, so still balanced: a
    /// provider active for the whole month, and one who is away this month but has a period on or after next month
    /// (on leave and returning) — balancing resumes when they come back. A provider with no FTE periods is always
    /// active and never departing.
    /// </summary>
    public bool IsDeparting(int providerId)
    {
        _fteByProvider ??= FtePeriods.ToLookup(x => x.ProviderId);
        var periods = _fteByProvider[providerId];
        if (!periods.Any()) return false;
        var nextMonth = FirstDay.AddMonths(1);
        if (periods.Any(p => p.FtePercent > 0 && (p.To is null || p.To >= nextMonth))) return false;
        return Days.Any(d => !IsActive(providerId, d));
    }

    /// <summary>
    /// A rule gives the slot a negative preference: the date is Avoid, Avoid strongly or Forbidden, or the facility
    /// is below the default (2, 1 or Cannot). Date preferences include day-of-week rules.
    /// </summary>
    public bool IsNegative(int providerId, int facilityId, DateOnly date) =>
        DatePreferenceOf(providerId, date) < DatePreference.Neutral
        || FacilityPreferenceOf(providerId, facilityId) < FacilityPreference.Default;

    /// <summary>
    /// How strongly the provider wants the slot: the date preference above neutral (Prefer 1, Prefer strongly or
    /// Must 2) plus the facility preference above the default (4 → 1, 5 → 2). 0 when nothing is affirmative, or
    /// when anything is negative (<see cref="IsNegative"/>).
    /// </summary>
    public int AffirmativeStrength(int providerId, int facilityId, DateOnly date)
    {
        if (IsNegative(providerId, facilityId, date)) return 0;
        var datePart = Math.Min(DatePreferenceOf(providerId, date), DatePreference.PreferStrongly);
        var facilityPart = FacilityPreferenceOf(providerId, facilityId) - FacilityPreference.Default;
        return Math.Max(0, datePart) + Math.Max(0, facilityPart);
    }

    /// <summary>
    /// A slot a no-balancing provider may cover: no rule gives it a negative preference, and the date (Prefer,
    /// Prefer strongly, Must) or the facility (4–5) gives it an affirmative one. Either is enough.
    /// </summary>
    public bool IsAffirmative(int providerId, int facilityId, DateOnly date) =>
        AffirmativeStrength(providerId, facilityId, date) > 0;

    /// <summary>Input errors (bad values, unknown ids). Empty when the problem is well formed.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (Month is < 1 or > 12) errors.Add($"Month {Month} is out of range.");
        var providerIds = Providers.Select(p => p.Id).ToHashSet();
        var facilityIds = Facilities.Select(f => f.Id).ToHashSet();
        if (providerIds.Count != Providers.Count) errors.Add("Duplicate provider ids.");
        if (facilityIds.Count != Facilities.Count) errors.Add("Duplicate facility ids.");
        CheckIdentifiers("Provider", "short name", ProviderShortName.Problem, ProviderShortName.Comparer,
            Providers.Select(p => (p.Id, p.Name, p.ShortName)), errors);
        CheckIdentifiers("Facility", "code", EntityCode.Problem, EntityCode.Comparer,
            Facilities.Select(f => (f.Id, f.Name, f.Code)), errors);

        foreach (var f in Facilities)
            if (CoveredWithProblem(f.Id, f.CoveredWithId, Facilities.Select(x => (x.Id, x.CoveredWithId))) is { } problem)
                errors.Add($"Facility {f.Name}: {problem}");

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

        foreach (var period in FtePeriods)
        {
            if (!providerIds.Contains(period.ProviderId)) errors.Add($"FTE period for unknown provider {period.ProviderId}.");
            if (period.FtePercent is < 0 or > 100) errors.Add($"FTE {period.FtePercent}% for provider {period.ProviderId} is out of range (0–100).");
            if (period.To < period.From) errors.Add($"FTE period for provider {period.ProviderId} ends ({period.To}) before it starts ({period.From}).");
        }
        foreach (var group in FtePeriods.GroupBy(x => x.ProviderId))
        {
            var ordered = group.OrderBy(x => x.From).ToList();
            for (var i = 1; i < ordered.Count; i++)
                if (ordered[i - 1].To is null || ordered[i - 1].To >= ordered[i].From)
                    errors.Add($"FTE periods for provider {group.Key} overlap ({ordered[i - 1].From} and {ordered[i].From}).");
        }

        foreach (var h in Holidays)
            if (h.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                errors.Add($"Holiday {h:yyyy-MM-dd} is a {h.DayOfWeek}; holidays must be entered on their observed weekday.");

        foreach (var a in History)
            if (a.Date >= FirstDay)
                errors.Add($"History assignment on {a.Date:yyyy-MM-dd} is not before {FirstDay:yyyy-MM-dd}.");

        foreach (var pin in Pins)
        {
            if (!providerIds.Contains(pin.ProviderId) || !facilityIds.Contains(pin.FacilityId) || !IsInMonth(pin.Date))
                errors.Add($"Pinned assignment on {pin.Date:yyyy-MM-dd} refers to an unknown provider/facility or a date outside the month.");
            else if (!RequiresCoverage(pin.FacilityId, pin.Date))
                errors.Add($"Pinned assignment on {pin.Date:yyyy-MM-dd} is at a facility that needs no coverage that day.");
        }
        foreach (var dup in Pins.GroupBy(p => (p.FacilityId, p.Date)).Where(g => g.Count() > 1))
            errors.Add($"Facility {dup.Key.FacilityId} has more than one pinned provider on {dup.Key.Date:yyyy-MM-dd}.");

        ValidateAdHocRules(errors, providerIds);
        return errors;
    }

    /// <summary>
    /// Why facility <paramref name="facilityId"/> can't be covered with <paramref name="hostId"/>, or null when it can
    /// (or when <paramref name="hostId"/> is null). <paramref name="all"/> is every facility with its current link;
    /// the facility's own entry there is ignored. One level only: a host is not linked itself, a linked facility is
    /// nobody's host, and a host has one linked facility.
    /// </summary>
    public static string? CoveredWithProblem(int facilityId, int? hostId, IEnumerable<(int Id, int? CoveredWithId)> all)
    {
        if (hostId is not { } host) return null;
        var others = all.Where(f => f.Id != facilityId).ToList();
        if (host == facilityId) return "a facility can't be covered with itself.";
        if (others.All(f => f.Id != host)) return $"it is covered with unknown facility {host}.";
        if (others.Any(f => f.Id == host && f.CoveredWithId is not null))
            return "it is covered with a facility that is itself covered with another; only one level is allowed.";
        if (others.Any(f => f.CoveredWithId == facilityId))
            return "another facility is covered with it, so it can't be covered with one itself.";
        if (others.Any(f => f.CoveredWithId == host))
            return "another facility is already covered with the same one; each facility can have only one.";
        return null;
    }

    /// <summary>Checks the identifier each entity is known by (provider short name, facility code): valid and unique.</summary>
    private static void CheckIdentifiers(string kind, string what, Func<string?, string?> problemOf, StringComparer comparer,
        IEnumerable<(int Id, string Name, string Value)> entities, List<string> errors)
    {
        var list = entities.ToList();
        foreach (var e in list)
            if (problemOf(e.Value) is { } problem) errors.Add($"{kind} {e.Name} ({e.Id}): {problem}");
        foreach (var group in list.Where(e => problemOf(e.Value) is null)
                     .GroupBy(e => e.Value.Trim(), comparer).Where(g => g.Count() > 1))
            errors.Add($"{kind} {what} \"{group.Key}\" is used by {string.Join(", ", group.Select(e => e.Name))}.");
    }

    private void ValidateAdHocRules(List<string> errors, HashSet<int> providerIds)
    {
        if (AdHocRules.Select(r => r.Id).Distinct().Count() != AdHocRules.Count) errors.Add("Duplicate ad hoc rule ids.");
        void Provider(AdHocRule r, int id)
        {
            if (!providerIds.Contains(id)) errors.Add($"Rule {r.Id} refers to unknown provider {id}.");
        }

        foreach (var rule in AdHocRules)
        {
            if (rule.To < rule.From) errors.Add($"Rule {rule.Id} ends before it starts.");
            switch (rule)
            {
                case DayOfWeekRule r:
                    Provider(r, r.ProviderId);
                    if (!DatePreference.IsValid(r.Preference) || r.Preference == DatePreference.Neutral)
                        errors.Add($"Rule {r.Id}: day-of-week preference {r.Preference} must be Forbidden, −2…+2 (not 0) or Must.");
                    if (r.Days.Count == 0) errors.Add($"Rule {r.Id}: no weekdays selected.");
                    break;
                case KeepApartRule r:
                    Provider(r, r.ProviderA);
                    Provider(r, r.ProviderB);
                    if (r.ProviderA == r.ProviderB) errors.Add($"Rule {r.Id}: a provider cannot be kept apart from themselves.");
                    break;
                case RequiresRule r:
                    Provider(r, r.ProviderId);
                    Provider(r, r.RequiredProviderId);
                    if (r.ProviderId == r.RequiredProviderId) errors.Add($"Rule {r.Id}: a provider cannot require themselves.");
                    break;
                case ConsecutiveDaysRule r:
                    if (r.ProviderId is { } id) Provider(r, id);
                    if (r.MaxDays < 1) errors.Add($"Rule {r.Id}: maximum consecutive days must be at least 1.");
                    break;
                case MonthlyLimitRule r:
                    Provider(r, r.ProviderId);
                    if (r.MinDays is null && r.MaxDays is null) errors.Add($"Rule {r.Id}: set a minimum, a maximum, or both.");
                    if (r.MinDays < 0 || r.MaxDays < 0) errors.Add($"Rule {r.Id}: day limits cannot be negative.");
                    if (r.MinDays > r.MaxDays) errors.Add($"Rule {r.Id}: minimum is above maximum.");
                    break;
            }
        }

        // Day-of-week rules that make the same date both Must and Forbidden.
        foreach (var p in Providers)
        foreach (var d in Days)
        {
            if (DatePreferences.ContainsKey((p.Id, d))) continue;
            var values = MatchingWeeklyRules(p.Id, d).Select(r => r.Preference).ToHashSet();
            if (values.Contains(DatePreference.Must) && values.Contains(DatePreference.Forbidden))
                errors.Add($"Day-of-week rules make {p.Name} both Must and Forbidden on {d:yyyy-MM-dd}.");
        }
    }
}
