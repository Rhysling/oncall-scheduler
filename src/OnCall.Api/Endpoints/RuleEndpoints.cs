using OnCall.Data;
using OnCall.Domain;

namespace OnCall.Api.Endpoints;

public enum RuleType { DayOfWeek, KeepApart, Requires, ConsecutiveDays, MonthlyLimit }

/// <summary>
/// One ad hoc rule as a flat form, so the UI can edit any type with one shape. Which fields apply:
/// <list type="bullet">
/// <item>DayOfWeek: ProviderId, Days, Preference (−3 Forbidden … +3 Must, not 0).</item>
/// <item>KeepApart: ProviderId and OtherProviderId (the pair), Strength, optional Days.</item>
/// <item>Requires: ProviderId (only works with…) OtherProviderId (the required provider), Strength, optional Days.</item>
/// <item>ConsecutiveDays: ProviderId (null = everyone), MaxDays, Strength.</item>
/// <item>MonthlyLimit: ProviderId, MinDays and/or MaxDays, Strength.</item>
/// </list>
/// </summary>
public sealed record RuleDto(
    int Id, RuleType Type, int? ProviderId, int? OtherProviderId, DayOfWeek[]? Days, int? Preference,
    RuleStrength? Strength, int? MinDays, int? MaxDays, DateOnly? From, DateOnly? To, bool Enabled, string? Note)
{
    public static RuleDto Of(AdHocRule rule) => rule switch
    {
        DayOfWeekRule r => Base(r, RuleType.DayOfWeek) with { ProviderId = r.ProviderId, Days = Sorted(r.Days), Preference = r.Preference },
        KeepApartRule r => Base(r, RuleType.KeepApart) with { ProviderId = r.ProviderA, OtherProviderId = r.ProviderB, Strength = r.Strength, Days = Sorted(r.Days) },
        RequiresRule r => Base(r, RuleType.Requires) with { ProviderId = r.ProviderId, OtherProviderId = r.RequiredProviderId, Strength = r.Strength, Days = Sorted(r.Days) },
        ConsecutiveDaysRule r => Base(r, RuleType.ConsecutiveDays) with { ProviderId = r.ProviderId, MaxDays = r.MaxDays, Strength = r.Strength },
        MonthlyLimitRule r => Base(r, RuleType.MonthlyLimit) with { ProviderId = r.ProviderId, MinDays = r.MinDays, MaxDays = r.MaxDays, Strength = r.Strength },
        _ => throw new ArgumentException($"Unknown rule type {rule.GetType().Name}."),
    };

    public AdHocRule ToRule(int id)
    {
        T Need<T>(T? value, string field) where T : struct =>
            value ?? throw new ArgumentException($"A {Type} rule needs {field}.");
        IReadOnlySet<DayOfWeek>? days = Days is { Length: > 0 } ? Days.ToHashSet() : null;

        AdHocRule rule = Type switch
        {
            RuleType.DayOfWeek => new DayOfWeekRule(Need(ProviderId, "a provider"),
                days ?? throw new ArgumentException("A DayOfWeek rule needs at least one weekday."), Need(Preference, "a preference")) { Id = id },
            RuleType.KeepApart => new KeepApartRule(Need(ProviderId, "a provider"), Need(OtherProviderId, "a second provider"), Need(Strength, "a strength"), days) { Id = id },
            RuleType.Requires => new RequiresRule(Need(ProviderId, "a provider"), Need(OtherProviderId, "a required provider"), Need(Strength, "a strength"), days) { Id = id },
            RuleType.ConsecutiveDays => new ConsecutiveDaysRule(ProviderId, Need(MaxDays, "a maximum"), Need(Strength, "a strength")) { Id = id },
            RuleType.MonthlyLimit => new MonthlyLimitRule(Need(ProviderId, "a provider"), MinDays, MaxDays, Need(Strength, "a strength")) { Id = id },
            _ => throw new ArgumentException($"Unknown rule type {Type}."),
        };
        return rule with { From = From, To = To, Enabled = Enabled, Note = string.IsNullOrWhiteSpace(Note) ? null : Note.Trim() };
    }

    private static RuleDto Base(AdHocRule r, RuleType type) =>
        new(r.Id, type, null, null, null, null, null, null, null, r.From, r.To, r.Enabled, r.Note);

    private static DayOfWeek[]? Sorted(IReadOnlySet<DayOfWeek>? days) => days?.OrderBy(d => ((int)d + 6) % 7).ToArray();
}

public static class RuleEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/rules").WithTags("Rules");
        group.MapGet("/", (RuleStore s) => TypedResults.Ok(s.All().Select(RuleDto.Of).ToList())).WithName("ListRules");
        group.MapPost("/", (RuleDto input, RuleStore s, ReferenceStore reference) =>
        {
            var rule = Validated(input.ToRule(0), reference);
            var id = s.Add(rule);
            return TypedResults.Created($"/api/rules/{id}", RuleDto.Of(rule with { Id = id }));
        }).WithName("AddRule");
        group.MapPut("/{id:int}", (int id, RuleDto input, RuleStore s, ReferenceStore reference) =>
        {
            s.Update(Validated(input.ToRule(id), reference));
            return TypedResults.NoContent();
        }).WithName("UpdateRule");
        group.MapDelete("/{id:int}", (int id, RuleStore s) => { s.Delete(id); return TypedResults.NoContent(); }).WithName("DeleteRule");
    }

    /// <summary>Runs the domain's rule validation (known providers, sensible values) on this one rule.</summary>
    private static AdHocRule Validated(AdHocRule rule, ReferenceStore reference)
    {
        var probe = new ScheduleProblem
        {
            Year = 2000, Month = 1,
            Providers = reference.Providers().Select(p => new Provider(p.Id, p.Name, p.ShortName, p.NoBalancing)).ToList(),
            Facilities = [],
            AdHocRules = [rule with { Id = 1 }],
        };
        var errors = probe.Validate();
        return errors.Count == 0 ? rule : throw new ArgumentException(string.Join(" ", errors));
    }
}
