namespace OnCall.Domain;

/// <param name="ShortName">Short name (see <see cref="ProviderShortName"/>), unique among providers.</param>
/// <param name="NoBalancing">
/// A "no balancing" provider (NBTP): left out of every balancing rule, assigned only to slots with an affirmative
/// preference and no negative one, and placed before everyone else (see <see cref="ScheduleProblem.IsAffirmative"/>).
/// </param>
public sealed record Provider(int Id, string Name, string ShortName, bool NoBalancing = false);

/// <param name="Code">Short abbreviation (see <see cref="EntityCode"/>), unique among facilities.</param>
/// <param name="CoveredWithId">
/// The facility this one is covered with, or null. A linked facility is covered by a no-balancing provider on their
/// own, or otherwise by the provider covering the facility it is covered with, who then covers both that day. See
/// <see cref="ScheduleProblem.HostOf"/>.
/// </param>
/// <param name="WeekendWithId">
/// The facility this one is covered with on weekend days (Fri–Sun), or null. On a weekend day no no-balancing provider
/// covers this one, the provider at that facility also covers it when covering that facility alone (not also its
/// "covered with" partner). See <see cref="ScheduleProblem.WeekendCoverOn"/>.
/// </param>
/// <param name="WeekendFallbackId">
/// The facility whose provider covers this one on a weekend day the <paramref name="WeekendWithId"/> facility's
/// provider can't (it is closed, its provider also covers its partner, or its provider can't cover this one), or
/// null. Needs
/// <paramref name="WeekendWithId"/>.
/// </param>
public sealed record Facility(int Id, string Name, string Code, int? CoveredWithId = null,
    int? WeekendWithId = null, int? WeekendFallbackId = null);

/// <summary>A facility's links to others, as <see cref="ScheduleProblem.LinkProblems"/> checks them.</summary>
public sealed record FacilityLinks(int Id, string Code, int? CoveredWithId, int? WeekendWithId, int? WeekendFallbackId);

/// <summary>How a weekend-covered facility (<see cref="Facility.WeekendWithId"/>) is covered on one day.</summary>
public enum WeekendCover
{
    /// <summary>By a provider of its own: a no-balancing provider, or anyone when no pairing applies.</summary>
    Own,
    /// <summary>By the provider at its weekend covered-with facility.</summary>
    With,
    /// <summary>By the provider at its weekend fallback facility.</summary>
    Fallback,
}

/// <summary>
/// The short code that identifies a facility: 2–5 characters after trimming, required, and unique among
/// facilities. Codes are stored in upper case: <see cref="Normalize"/> converts them.
/// </summary>
public static class EntityCode
{
    public const int MinLength = 2;
    public const int MaxLength = 5;

    /// <summary>Why <paramref name="code"/> is not a valid code, or null when it is.</summary>
    public static string? Problem(string? code)
    {
        var trimmed = code?.Trim() ?? "";
        if (trimmed.Length == 0) return "Code is required.";
        if (trimmed.Length is < MinLength or > MaxLength)
            return $"Code must be {MinLength}–{MaxLength} characters (\"{trimmed}\" has {trimmed.Length}).";
        return null;
    }

    /// <summary>The trimmed code in upper case; throws <see cref="ArgumentException"/> when it is not valid.</summary>
    public static string Normalize(string? code) =>
        Problem(code) is { } problem ? throw new ArgumentException(problem) : code!.Trim().ToUpperInvariant();

    /// <summary>Codes are compared ignoring case (they are stored upper case, but input may not be).</summary>
    public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
}

/// <summary>
/// The short name that identifies a provider where space is short: 2–12 characters after trimming, required, and
/// unique among providers ignoring case. It keeps the case it was typed in: <see cref="Normalize"/> only trims.
/// </summary>
public static class ProviderShortName
{
    public const int MinLength = 2;
    public const int MaxLength = 12;

    /// <summary>Why <paramref name="shortName"/> is not a valid short name, or null when it is.</summary>
    public static string? Problem(string? shortName)
    {
        var trimmed = shortName?.Trim() ?? "";
        if (trimmed.Length == 0) return "Short name is required.";
        if (trimmed.Length is < MinLength or > MaxLength)
            return $"Short name must be {MinLength}–{MaxLength} characters (\"{trimmed}\" has {trimmed.Length}).";
        return null;
    }

    /// <summary>The trimmed short name; throws <see cref="ArgumentException"/> when it is not valid.</summary>
    public static string Normalize(string? shortName) =>
        Problem(shortName) is { } problem ? throw new ArgumentException(problem) : shortName!.Trim();

    /// <summary>Short names are unique ignoring case: "Smith" and "smith" can't both be used.</summary>
    public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
}

/// <summary>Provider <see cref="ProviderId"/> covers facility <see cref="FacilityId"/> for the whole of <see cref="Date"/>.</summary>
public sealed record Assignment(int FacilityId, DateOnly Date, int ProviderId);

/// <summary>Provider × date preference scale. The endpoints are hard constraints; the middle is soft.</summary>
public static class DatePreference
{
    public const int Forbidden = -3;
    public const int AvoidStrongly = -2;
    public const int Avoid = -1;
    public const int Neutral = 0;
    public const int Prefer = 1;
    public const int PreferStrongly = 2;
    public const int Must = 3;

    public static bool IsValid(int value) => value is >= Forbidden and <= Must;
}

/// <summary>Provider × facility preference scale. Only the bottom (Cannot) is hard; the top never forces.</summary>
public static class FacilityPreference
{
    public const int Cannot = 0;
    public const int Lowest = 1;
    public const int Default = 3;
    public const int Highest = 5;

    public static bool IsValid(int value) => value is >= Cannot and <= Highest;
}

/// <summary>
/// A provider's FTE percentage (0–100) from <see cref="From"/> through <see cref="To"/> (inclusive; null = open-ended).
/// A provider is active only on days covered by a period with FTE &gt; 0. A provider with no periods at all is
/// treated as 100% and always active.
/// </summary>
public sealed record FtePeriod(int ProviderId, DateOnly From, DateOnly? To, int FtePercent)
{
    public bool Covers(DateOnly date) => date >= From && (To is null || date <= To);
}

public static class CalendarRules
{
    /// <summary>Weekends are Friday, Saturday and Sunday.</summary>
    public static bool IsWeekend(DateOnly date) =>
        date.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday;
}

/// <summary>
/// Objective weights. Integers, because CP-SAT needs integer coefficients.
/// Preference weights are per preference level. Balance weights are per tenth of a day of deviation from a
/// provider's fair share (so 4 means 40 per whole day), applied to the sum of all deviations plus the largest one (among providers active that month).
/// Weekend weights are per handoff (provider change at a facility Fri→Sat or Sat→Sun), per back-to-back pair, and
/// per split weekend (one provider on Friday and Sunday at a facility, someone else on Saturday; this comes on top
/// of its two handoffs, so a 2+1 weekend keeps the pair of days together).
/// AdHocRule is per strength level per occurrence of a soft ad hoc rule (Mild = 1×, Strong = 2×).
/// A weight of 0 switches the rule off.
/// </summary>
public sealed record ScoringWeights(
    int DatePreference = 10,
    int FacilityPreference = 3,
    int BalanceTotalMonth = 1,
    int BalanceTotalRolling = 4,
    int BalanceWeekendRolling = 3,
    int BalanceHolidayRolling = 3,
    int WeekendHandoff = 20,
    int BackToBackWeekends = 40,
    int AdHocRule = 10,
    int SplitWeekend = 60)
{
    public static ScoringWeights Default { get; } = new();
}
