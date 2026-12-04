using System.Text.Json;
using OnCall.Domain;

namespace OnCall.Data;

/// <summary>
/// Serializes a whole <see cref="ScheduleProblem"/> to JSON and back, so a solver run's inputs are stored with
/// the run and can be re-solved or re-scored exactly as they were.
/// </summary>
public static class ProblemSnapshot
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    private sealed record Snapshot(
        int Year, int Month,
        List<Provider> Providers, List<Facility> Facilities,
        List<DatePref> DatePreferences, List<FacilityPref> FacilityPreferences,
        List<FacilityDay> NoCoverageNeeded, List<FtePeriod> FtePeriods, List<DateOnly> Holidays,
        List<Assignment> History, DateOnly? HistoryStartsOn,
        List<StoredRule> AdHocRules, ScoringWeights Weights);

    private sealed record DatePref(int ProviderId, DateOnly Date, int Value);
    private sealed record FacilityPref(int ProviderId, int FacilityId, int Value);
    private sealed record FacilityDay(int FacilityId, DateOnly Date);
    private sealed record StoredRule(int Id, string Type, JsonElement Params, DateOnly? From, DateOnly? To, bool Enabled, string? Note);

    public static string ToJson(ScheduleProblem p) => JsonSerializer.Serialize(new Snapshot(
        p.Year, p.Month,
        p.Providers.ToList(), p.Facilities.ToList(),
        p.DatePreferences.Select(kv => new DatePref(kv.Key.ProviderId, kv.Key.Date, kv.Value)).OrderBy(x => x.Date).ThenBy(x => x.ProviderId).ToList(),
        p.FacilityPreferences.Select(kv => new FacilityPref(kv.Key.ProviderId, kv.Key.FacilityId, kv.Value)).OrderBy(x => x.ProviderId).ThenBy(x => x.FacilityId).ToList(),
        p.NoCoverageNeeded.Select(x => new FacilityDay(x.FacilityId, x.Date)).OrderBy(x => x.Date).ThenBy(x => x.FacilityId).ToList(),
        p.FtePeriods.ToList(), p.Holidays.Order().ToList(),
        p.History.ToList(), p.HistoryStartsOn,
        p.AdHocRules.Select(r =>
        {
            var (type, json) = AdHocRuleJson.ToStored(r);
            return new StoredRule(r.Id, type, JsonDocument.Parse(json).RootElement.Clone(), r.From, r.To, r.Enabled, r.Note);
        }).ToList(),
        p.Weights), Options);

    public static ScheduleProblem FromJson(string json)
    {
        var s = JsonSerializer.Deserialize<Snapshot>(json, Options) ?? throw new InvalidDataException("Empty problem snapshot.");
        return new ScheduleProblem
        {
            Year = s.Year,
            Month = s.Month,
            Providers = s.Providers,
            Facilities = s.Facilities,
            DatePreferences = s.DatePreferences.ToDictionary(x => (x.ProviderId, x.Date), x => x.Value),
            FacilityPreferences = s.FacilityPreferences.ToDictionary(x => (x.ProviderId, x.FacilityId), x => x.Value),
            NoCoverageNeeded = s.NoCoverageNeeded.Select(x => (x.FacilityId, x.Date)).ToHashSet(),
            FtePeriods = s.FtePeriods,
            Holidays = s.Holidays.ToHashSet(),
            History = s.History,
            HistoryStartsOn = s.HistoryStartsOn,
            AdHocRules = s.AdHocRules
                .Select(r => AdHocRuleJson.FromStored(r.Type, r.Params.GetRawText(), r.Id, r.From, r.To, r.Enabled, r.Note))
                .ToList(),
            Weights = s.Weights,
        };
    }
}
