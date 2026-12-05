using OnCall.Data;
using OnCall.Domain;

namespace OnCall.Api.Endpoints;

public sealed record HistoryStartDto(DateOnly? Date);

public static class SettingsEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/settings").WithTags("Settings");
        group.MapGet("/weights", (SettingsStore s) => TypedResults.Ok(s.Weights())).WithName("GetWeights");
        group.MapGet("/weights/defaults", () => TypedResults.Ok(ScoringWeights.Default)).WithName("GetDefaultWeights");
        group.MapPut("/weights", (ScoringWeights weights, SettingsStore s) =>
        {
            if (typeof(ScoringWeights).GetProperties().Any(p => p.PropertyType == typeof(int) && (int)p.GetValue(weights)! < 0))
                throw new ArgumentException("Weights cannot be negative.");
            s.SetWeights(weights);
            return TypedResults.NoContent();
        }).WithName("SetWeights");
        group.MapGet("/history-start", (SettingsStore s) => TypedResults.Ok(new HistoryStartDto(s.HistoryStartsOn()))).WithName("GetHistoryStart");
        group.MapPut("/history-start", (HistoryStartDto input, SettingsStore s) =>
        {
            s.SetHistoryStartsOn(input.Date);
            return TypedResults.NoContent();
        }).WithName("SetHistoryStart");
    }
}
