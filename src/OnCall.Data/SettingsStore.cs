using System.Text.Json;
using System.Text.Json.Nodes;
using OnCall.Domain;

namespace OnCall.Data;

/// <summary>Key/value settings: scoring weights and the history start date.</summary>
public sealed class SettingsStore(Db db)
{
    private const string WeightsKey = "scoring_weights";
    private const string HistoryStartKey = "history_starts_on";

    /// <summary>Stored weights over the defaults: a weight added in a later version keeps its default until set.</summary>
    public ScoringWeights Weights()
    {
        var json = Get(WeightsKey);
        if (json is null) return ScoringWeights.Default;
        var weights = ScoringWeights.Default with { };
        foreach (var (name, value) in JsonNode.Parse(json)!.AsObject())
            if (typeof(ScoringWeights).GetProperty(name) is { PropertyType: var t } property && t == typeof(int) && value is not null)
                property.SetValue(weights, value.GetValue<int>()); // init-only setter on a fresh copy
        return weights;
    }

    public void SetWeights(ScoringWeights weights) => Set(WeightsKey, JsonSerializer.Serialize(weights));

    public DateOnly? HistoryStartsOn() => Get(HistoryStartKey) is { } s ? Dates.Parse(s) : null;

    public void SetHistoryStartsOn(DateOnly? date)
    {
        if (date is { } d) Set(HistoryStartKey, Dates.Format(d));
        else Delete(HistoryStartKey);
    }

    public string? Get(string key)
    {
        using var s = db.Open();
        return s.Scalar<string>("SELECT value FROM setting WHERE key = $k", ("$k", key));
    }

    public void Set(string key, string value)
    {
        using var s = db.Open();
        s.Execute("INSERT INTO setting (key, value) VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = excluded.value",
            ("$k", key), ("$v", value));
    }

    public void Delete(string key)
    {
        using var s = db.Open();
        s.Execute("DELETE FROM setting WHERE key = $k", ("$k", key));
    }
}
