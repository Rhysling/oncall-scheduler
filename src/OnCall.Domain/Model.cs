namespace OnCall.Domain;

public sealed record Provider(int Id, string Name);

public sealed record Facility(int Id, string Name);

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
/// provider's fair share (so 4 means 40 per whole day), applied to the sum of all deviations plus the largest one.
/// Weekend weights are per handoff (provider change at a facility Fri→Sat or Sat→Sun) and per back-to-back pair.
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
    int AdHocRule = 10)
{
    public static ScoringWeights Default { get; } = new();
}
