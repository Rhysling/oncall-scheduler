using System.Text.Json.Nodes;
using OnCall.Domain;

namespace OnCall.Data;

/// <summary>
/// Maps each ad hoc rule type to (type name, JSON parameters) and back. The shared fields (id, dates, enabled,
/// note) live in their own columns. Weekdays are stored by name ("Monday"), strengths by name ("Mild").
/// </summary>
public static class AdHocRuleJson
{
    public static (string Type, string Params) ToStored(AdHocRule rule) => rule switch
    {
        DayOfWeekRule r => ("DayOfWeek", new JsonObject
        {
            ["providerId"] = r.ProviderId,
            ["days"] = Days(r.Days),
            ["preference"] = r.Preference,
        }.ToJsonString()),
        KeepApartRule r => ("KeepApart", new JsonObject
        {
            ["providerA"] = r.ProviderA,
            ["providerB"] = r.ProviderB,
            ["strength"] = r.Strength.ToString(),
            ["days"] = r.Days is null ? null : Days(r.Days),
        }.ToJsonString()),
        RequiresRule r => ("Requires", new JsonObject
        {
            ["providerId"] = r.ProviderId,
            ["requiredProviderId"] = r.RequiredProviderId,
            ["strength"] = r.Strength.ToString(),
            ["days"] = r.Days is null ? null : Days(r.Days),
        }.ToJsonString()),
        ConsecutiveDaysRule r => ("ConsecutiveDays", new JsonObject
        {
            ["providerId"] = r.ProviderId,
            ["maxDays"] = r.MaxDays,
            ["strength"] = r.Strength.ToString(),
        }.ToJsonString()),
        MonthlyLimitRule r => ("MonthlyLimit", new JsonObject
        {
            ["providerId"] = r.ProviderId,
            ["minDays"] = r.MinDays,
            ["maxDays"] = r.MaxDays,
            ["strength"] = r.Strength.ToString(),
        }.ToJsonString()),
        _ => throw new ArgumentException($"Unknown rule type {rule.GetType().Name}."),
    };

    public static AdHocRule FromStored(string type, string json, int id, DateOnly? from, DateOnly? to, bool enabled, string? note)
    {
        var o = JsonNode.Parse(json)!.AsObject();
        AdHocRule rule = type switch
        {
            "DayOfWeek" => new DayOfWeekRule(Int(o, "providerId"), Days(o["days"])!, Int(o, "preference")) { Id = id },
            "KeepApart" => new KeepApartRule(Int(o, "providerA"), Int(o, "providerB"), Strength(o), Days(o["days"])) { Id = id },
            "Requires" => new RequiresRule(Int(o, "providerId"), Int(o, "requiredProviderId"), Strength(o), Days(o["days"])) { Id = id },
            "ConsecutiveDays" => new ConsecutiveDaysRule(o["providerId"]?.GetValue<int>(), Int(o, "maxDays"), Strength(o)) { Id = id },
            "MonthlyLimit" => new MonthlyLimitRule(Int(o, "providerId"), o["minDays"]?.GetValue<int>(), o["maxDays"]?.GetValue<int>(), Strength(o)) { Id = id },
            _ => throw new InvalidDataException($"Unknown rule type '{type}'."),
        };
        return rule with { From = from, To = to, Enabled = enabled, Note = note };
    }

    private static JsonArray Days(IReadOnlySet<DayOfWeek> days) =>
        new(days.OrderBy(d => ((int)d + 6) % 7).Select(d => (JsonNode)JsonValue.Create(d.ToString())!).ToArray());

    private static HashSet<DayOfWeek>? Days(JsonNode? node) =>
        node is JsonArray a ? a.Select(x => Enum.Parse<DayOfWeek>(x!.GetValue<string>())).ToHashSet() : null;

    private static int Int(JsonObject o, string name) =>
        o[name]?.GetValue<int>() ?? throw new InvalidDataException($"Rule parameter '{name}' is missing.");

    private static RuleStrength Strength(JsonObject o) => Enum.Parse<RuleStrength>(o["strength"]!.GetValue<string>());
}
