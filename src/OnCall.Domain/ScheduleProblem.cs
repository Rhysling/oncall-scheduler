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

    // ---- Weekend-covered facilities (Facility.WeekendWithId / WeekendFallbackId) ----
    //
    // A weekend-covered facility W names a facility it is covered with on weekend days (its "weekend with", F) and
    // optionally a fallback (B). In practice W = SLH, F = AH (SEO is covered with AH every day) and B = MBMC. On a
    // weekend day W needs coverage, no no-balancing provider covers it, and no balanced provider who must work that day
    // can cover only W (MustWorkOnlyAt: that provider takes W alone) (WeekendCoverOn):
    //  - if F needs coverage and its provider covers F alone (not also F's "covered with" partner: the facility linked
    //    to it, or its host), and may cover W, that provider covers both;
    //  - else (F closed, F's provider also covering its partner, or F's provider not allowed at W) B's provider covers
    //    both, if B needs coverage and its provider may cover W;
    //  - otherwise W has its own provider.
    // Whether W is paired at all depends only on where the no-balancing providers are, so it is settled once they are
    // placed: a balanced provider at F who can't cover W passes W to B when B can take it, and is kept off F when B
    // can't; a balanced provider who can't cover W is kept off B on the days B's provider has to take it. Which
    // partner W is paired with can also depend on that balanced provider at F. A paired day counts once (through F or
    // B), like a linked facility's.

    private Dictionary<int, Facility>? _facilityById;

    private Facility? FacilityById(int id)
    {
        _facilityById ??= Facilities.ToDictionary(f => f.Id);
        return _facilityById.GetValueOrDefault(id);
    }

    /// <summary>The facility a weekend-covered facility is covered with on weekends, or null.</summary>
    public int? WeekendWithOf(int facilityId) => FacilityById(facilityId)?.WeekendWithId;

    /// <summary>The weekend fallback of a weekend-covered facility, or null.</summary>
    public int? WeekendFallbackOf(int facilityId) => FacilityById(facilityId)?.WeekendWithId is null ? null : FacilityById(facilityId)?.WeekendFallbackId;

    public bool IsWeekendCovered(int facilityId) => WeekendWithOf(facilityId) is not null;

    /// <summary>
    /// The facilities a facility may be covered together with on a date, by one provider as one day of work: a linked
    /// facility's host on any day; a weekend-covered facility's weekend-with and fallback facilities on weekend days.
    /// Empty for every other facility (and for a weekend-covered one on a weekday).
    /// </summary>
    public IReadOnlyList<int> PartnersOf(int facilityId, DateOnly date)
    {
        if (HostOf(facilityId) is { } h) return [h];
        if (!CalendarRules.IsWeekend(date) || WeekendWithOf(facilityId) is not { } w) return [];
        return WeekendFallbackOf(facilityId) is { } b ? [w, b] : [w];
    }

    /// <summary>
    /// The one-facility-a-day rule: a provider covers one facility, or two that may be covered together on that date
    /// (<see cref="PartnersOf"/>): a host and its linked facility, or on a weekend a weekend-covered facility and its
    /// weekend-with or fallback facility.
    /// </summary>
    public bool IsOneDayOfWork(IReadOnlyCollection<int> facilityIds, DateOnly date) => facilityIds.Count switch
    {
        <= 1 => true,
        2 => facilityIds.Any(f => PartnersOf(f, date).Any(facilityIds.Contains)),
        _ => false,
    };

    /// <summary>
    /// Whether an assignment counts toward the provider's day: false for a linked or weekend-covered facility covered
    /// together with a partner (<see cref="PartnersOf"/>) by the same provider (the partner's assignment carries the
    /// day). <paramref name="facilitiesThatDay"/> are all of the provider's facilities on <paramref name="date"/>.
    /// </summary>
    public bool CountsAsOwnDay(int facilityId, DateOnly date, IReadOnlyCollection<int> facilitiesThatDay) =>
        !PartnersOf(facilityId, date).Any(facilitiesThatDay.Contains);

    /// <summary>
    /// How weekend-covered facility <paramref name="facilityId"/> is to be covered on <paramref name="date"/>, given
    /// where the no-balancing providers are: <paramref name="noBalancingAt"/> gives the no-balancing provider covering
    /// a facility that day, or null. <see cref="WeekendCover.Own"/> for any other facility or day, or when W needs no
    /// coverage. See the rules above. <paramref name="providerAt"/> gives any facility's provider that day: with it, a
    /// balanced provider at F who may not cover W gives <see cref="WeekendCover.Fallback"/> when the fallback can take
    /// W. Without it (enough to tell paired days from <see cref="WeekendCover.Own"/> ones) that day reads as
    /// <see cref="WeekendCover.With"/>.
    /// </summary>
    public WeekendCover WeekendCoverOn(int facilityId, DateOnly date, Func<int, int?> noBalancingAt,
        Func<int, int?>? providerAt = null)
    {
        if (!CalendarRules.IsWeekend(date) || WeekendWithOf(facilityId) is not { } with
            || !RequiresCoverage(facilityId, date) || noBalancingAt(facilityId) is not null
            || MustWorkOnlyAt(facilityId, date))
            return WeekendCover.Own;

        var fallbackCan = WeekendFallbackOf(facilityId) is { } fallback && RequiresCoverage(fallback, date)
            && (noBalancingAt(fallback) is not { } qb || IsEligible(qb, facilityId, date));
        if (RequiresCoverage(with, date))
        {
            var atWith = noBalancingAt(with);
            if (!WithCoversPartner(with, date, atWith, noBalancingAt)
                && (atWith is not { } q || IsEligible(q, facilityId, date)))
            {
                // A balanced provider at F who can't cover W passes it to the fallback, when the fallback can take it.
                var balancedCannot = atWith is null && providerAt?.Invoke(with) is { } pf && !IsEligible(pf, facilityId, date);
                return balancedCannot && fallbackCan ? WeekendCover.Fallback : WeekendCover.With;
            }
        }
        return fallbackCan ? WeekendCover.Fallback : WeekendCover.Own;
    }

    /// <summary>
    /// Whether a balanced provider must work on <paramref name="date"/> (date preference Must) and may cover no facility
    /// needing coverage that day but weekend-covered facility <paramref name="facilityId"/> (a linked facility doesn't
    /// count: a balanced provider covers it only with its host). Such a provider takes W on their own, so W has its own
    /// provider that day (decision 23): the Must wins over the pairing. Settled from the inputs alone, like the
    /// no-balancing placements, so fairness totals stay fixed.
    /// </summary>
    public bool MustWorkOnlyAt(int facilityId, DateOnly date) =>
        Providers.Any(p => !p.NoBalancing
            && DatePreferenceOf(p.Id, date) == DatePreference.Must
            && IsEligible(p.Id, facilityId, date)
            && !Facilities.Any(f => f.Id != facilityId && !IsLinked(f.Id)
                && RequiresCoverage(f.Id, date) && IsEligible(p.Id, f.Id, date)));

    /// <summary>
    /// The partner a weekend-with facility shares its provider with every day (<see cref="Facility.CoveredWithId"/>):
    /// its host when it is linked, or the facility linked to it when it is a host; null when it has none.
    /// </summary>
    public int? EverydayPartnerOf(int facilityId) => HostOf(facilityId) ?? LinkedOf(facilityId);

    /// <summary>
    /// Whether the provider at weekend-with facility <paramref name="with"/> (<paramref name="atWith"/>, the
    /// no-balancing provider there, or null for a balanced one) also covers its everyday partner on
    /// <paramref name="date"/>, judged from the no-balancing providers' placements alone (decision 15): a balanced
    /// provider at a linked facility always covers its host too; the provider at a host covers the facility linked to it
    /// unless another no-balancing provider does.
    /// </summary>
    private bool WithCoversPartner(int with, DateOnly date, int? atWith, Func<int, int?> noBalancingAt)
    {
        if (EverydayPartnerOf(with) is not { } partner || !RequiresCoverage(partner, date)) return false;
        var atPartner = noBalancingAt(partner);
        return IsLinked(with)
            ? atWith is null || atPartner == atWith
            : atPartner is null || atPartner == atWith;
    }

    /// <summary>
    /// <see cref="WeekendCoverOn"/> for a schedule (or the no-balancing providers' part of one): the providers are
    /// read from <paramref name="assignments"/>.
    /// </summary>
    public Func<int, DateOnly, WeekendCover> WeekendCoverFor(IEnumerable<Assignment> assignments)
    {
        var noBalancing = new Dictionary<(int, DateOnly), int>();
        var any = new Dictionary<(int, DateOnly), int>();
        foreach (var a in assignments)
        {
            any.TryAdd((a.FacilityId, a.Date), a.ProviderId);
            if (IsNoBalancing(a.ProviderId)) noBalancing.TryAdd((a.FacilityId, a.Date), a.ProviderId);
        }
        return (f, d) => WeekendCoverOn(f, d, x => noBalancing.TryGetValue((x, d), out var p) ? p : null,
            x => any.TryGetValue((x, d), out var p) ? p : null);
    }

    /// <summary>
    /// Whether a facility-day is shared out by balancing: it needs coverage, it isn't a linked facility (those count
    /// through their host), and it isn't a weekend-covered facility's day paired with another facility
    /// (<paramref name="cover"/>, from <see cref="WeekendCoverFor"/>).
    /// </summary>
    public bool IsBalancedSlot(int facilityId, DateOnly date, Func<int, DateOnly, WeekendCover> cover) =>
        RequiresCoverage(facilityId, date) && !IsLinked(facilityId) && cover(facilityId, date) == WeekendCover.Own;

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
        errors.AddRange(LinkProblems(Facilities.Select(f => new FacilityLinks(f.Id, f.Code, f.CoveredWithId, f.WeekendWithId, f.WeekendFallbackId)).ToList()));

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

    /// <summary>
    /// What is wrong with the weekend links (<see cref="Facility.WeekendWithId"/>, <see cref="Facility.WeekendFallbackId"/>)
    /// of a set of facilities, as messages naming the facilities by code; empty when nothing is. The rules keep any
    /// provider to at most two facilities a day: a weekend-covered facility W is not linked to or by another
    /// ("covered with"); its weekend-with facility may be linked or a host (its provider then takes W only when covering
    /// it alone); its fallback is neither linked nor has a facility linked to it; neither is weekend-covered itself;
    /// and each facility is named (as weekend-with or fallback) by one weekend-covered facility at most.
    /// </summary>
    public static IReadOnlyList<string> LinkProblems(IReadOnlyList<FacilityLinks> all)
    {
        var problems = new List<string>();
        var byId = all.ToDictionary(f => f.Id);
        string Code(int id) => byId.TryGetValue(id, out var f) ? f.Code : $"#{id}";

        foreach (var w in all.Where(f => f.WeekendWithId is not null || f.WeekendFallbackId is not null))
        {
            var me = w.Code;
            if (w.WeekendWithId is not { } with)
            {
                problems.Add($"{me}: a weekend fallback needs a facility it is covered with on weekends.");
                continue;
            }
            var named = new List<(int Id, string Role)> { (with, "weekend covered-with facility") };
            if (w.WeekendFallbackId is { } fb) named.Add((fb, "weekend fallback"));

            foreach (var (id, role) in named)
            {
                if (id == w.Id) problems.Add($"{me}: its {role} can't be itself.");
                else if (!byId.ContainsKey(id)) problems.Add($"{me}: its {role} is unknown facility {id}.");
            }
            if (w.WeekendFallbackId == with) problems.Add($"{me}: the weekend fallback must be a different facility from the one it is covered with on weekends.");
            if (w.CoveredWithId is not null)
                problems.Add($"{me}: it is covered with {Code(w.CoveredWithId.Value)} every day, so it can't also be covered with another on weekends.");
            foreach (var linked in all.Where(f => f.CoveredWithId == w.Id))
                problems.Add($"{me}: {linked.Code} is covered with it, so it can't be covered with another on weekends.");

            foreach (var (id, role) in named.Where(n => n.Id != w.Id && byId.ContainsKey(n.Id)))
            {
                var other = byId[id];
                // The weekend-with facility may have an everyday partner: its provider takes W only when covering it
                // alone. The fallback's provider always takes W, so the fallback may have none.
                if (role == "weekend fallback" && other.CoveredWithId is not null)
                    problems.Add($"{me}: its {role} {other.Code} is itself covered with {Code(other.CoveredWithId.Value)}, so its provider may already cover two facilities.");
                if (role == "weekend fallback" && all.FirstOrDefault(f => f.CoveredWithId == id) is { } l)
                    problems.Add($"{me}: its weekend fallback {other.Code} has {l.Code} covered with it, so its provider may already cover two facilities.");
                if (other.WeekendWithId is not null || other.WeekendFallbackId is not null)
                    problems.Add($"{me}: its {role} {other.Code} is itself covered with another on weekends; only one level is allowed.");
                foreach (var w2 in all.Where(f => f.Id != w.Id && (f.WeekendWithId == id || f.WeekendFallbackId == id)))
                    problems.Add($"{me}: {other.Code} is already named for weekend coverage of {w2.Code}; a facility can be named by only one.");
            }
        }
        return problems.Distinct().ToList();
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
