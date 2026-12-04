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

/// <summary>Objective weights. Integers, because CP-SAT needs integer coefficients.</summary>
public sealed record ScoringWeights(int DatePreference = 10, int FacilityPreference = 3)
{
    public static ScoringWeights Default { get; } = new();
}
