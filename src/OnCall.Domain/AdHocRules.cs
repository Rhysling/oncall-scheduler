namespace OnCall.Domain;

/// <summary>How strongly a soft ad hoc rule applies, or Hard for a rule that must hold.</summary>
public enum RuleStrength
{
    Mild = 1,
    Strong = 2,
    Hard = 3,
}

/// <summary>
/// Base for administrator-defined rules. Each rule type is stored as its type name plus JSON parameters.
/// Soft rules cost <c>strength × ScoringWeights.AdHocRule</c> per occurrence.
/// </summary>
public abstract record AdHocRule
{
    public required int Id { get; init; }
    /// <summary>First day the rule applies (null = no start).</summary>
    public DateOnly? From { get; init; }
    /// <summary>Last day the rule applies (null = no end).</summary>
    public DateOnly? To { get; init; }
    public bool Enabled { get; init; } = true;
    public string? Note { get; init; }

    public bool AppliesOn(DateOnly date) => Enabled && (From is null || date >= From) && (To is null || date <= To);
}

/// <summary>
/// 1. A standing date preference for the given weekdays, on the date-preference scale (Forbidden … Must).
/// A preference entered for a specific date takes precedence.
/// </summary>
public sealed record DayOfWeekRule(int ProviderId, IReadOnlySet<DayOfWeek> Days, int Preference) : AdHocRule;

/// <summary>2. Providers A and B should not both be on call on the same day (any facilities).</summary>
public sealed record KeepApartRule(int ProviderA, int ProviderB, RuleStrength Strength, IReadOnlySet<DayOfWeek>? Days = null) : AdHocRule;

/// <summary>3. <see cref="ProviderId"/> should only be on call on days <see cref="RequiredProviderId"/> is also on call.</summary>
public sealed record RequiresRule(int ProviderId, int RequiredProviderId, RuleStrength Strength, IReadOnlySet<DayOfWeek>? Days = null) : AdHocRule;

/// <summary>
/// 4. No more than <see cref="MaxDays"/> on-call days in a row. ProviderId null = everyone; a provider's own rule
/// replaces the everyone rule for that provider. Soft cost is charged per day beyond the limit.
/// </summary>
public sealed record ConsecutiveDaysRule(int? ProviderId, int MaxDays, RuleStrength Strength) : AdHocRule;

/// <summary>5. Minimum and/or maximum on-call days in a month. Soft cost is charged per day outside the range.</summary>
public sealed record MonthlyLimitRule(int ProviderId, int? MinDays, int? MaxDays, RuleStrength Strength) : AdHocRule;
