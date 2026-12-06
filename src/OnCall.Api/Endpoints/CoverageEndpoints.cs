using OnCall.Data;

namespace OnCall.Api.Endpoints;

public sealed record ImportResult(bool DryRun, int Rows, int Imported, DateOnly? From, DateOnly? To, IReadOnlyList<CsvError> Errors,
    DateOnly? HistoryStartSetTo);

public sealed record ActualInput(int ProviderId, string? Note);

/// <summary>History import, actual coverage, and the coverage of record (actual, else published).</summary>
public static class CoverageEndpoints
{
    private const long MaxImportBytes = 5 * 1024 * 1024;

    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/coverage").WithTags("Coverage");

        group.MapGet("/", (DateOnly from, DateOnly to, CoverageStore s) => TypedResults.Ok(s.CoverageOfRecord(from, to)))
            .WithName("CoverageOfRecord");
        group.MapGet("/actuals", (DateOnly from, DateOnly to, CoverageStore s) => TypedResults.Ok(s.Actuals(from, to)))
            .WithName("ListActuals");
        group.MapPut("/actuals/{facilityId:int}/{date}", (int facilityId, DateOnly date, ActualInput input, CoverageStore s) =>
        {
            s.RecordActual(facilityId, date, input.ProviderId, input.Note);
            return TypedResults.NoContent();
        }).WithName("RecordActual");
        group.MapDelete("/actuals/{facilityId:int}/{date}", (int facilityId, DateOnly date, CoverageStore s) =>
        {
            s.RemoveActual(facilityId, date);
            return TypedResults.NoContent();
        }).WithName("RemoveActual");

        // History import: CSV in the request body (text/csv). All or nothing: any error and nothing is imported.
        group.MapPost("/import", async (HttpRequest request, bool? dryRun, CoverageStore coverage, ReferenceStore reference, SettingsStore settings) =>
        {
            if (request.ContentLength > MaxImportBytes) throw new ArgumentException("The file is larger than 5 MB.");
            using var reader = new StreamReader(request.Body);
            var text = await reader.ReadToEndAsync();

            var providers = reference.Providers().Select(p => (p.Id, p.Name, p.ShortName)).ToList();
            var facilityRows = reference.Facilities();
            var facilities = facilityRows.Select(f => (f.Id, f.Name, f.Code)).ToList();
            var hostOf = facilityRows.Where(f => f.CoveredWithId is not null).ToDictionary(f => f.Id, f => f.CoveredWithId!.Value);
            var (rows, errors) = HistoryCsv.Parse(text, providers, facilities, hostOf);
            DateOnly? from = rows.Count > 0 ? rows.Min(r => r.Date) : null;
            DateOnly? to = rows.Count > 0 ? rows.Max(r => r.Date) : null;

            if (errors.Count > 0 || dryRun == true)
                return TypedResults.Ok(new ImportResult(dryRun == true, rows.Count, 0, from, to, errors, null));

            var imported = coverage.Import(rows, "imported history");
            // Balancing windows shouldn't reach back before imported history starts.
            DateOnly? historyStart = null;
            if (from is { } first && settings.HistoryStartsOn() is null)
            {
                historyStart = new DateOnly(first.Year, first.Month, 1);
                settings.SetHistoryStartsOn(historyStart);
            }
            return TypedResults.Ok(new ImportResult(false, rows.Count, imported, from, to, [], historyStart));
        })
        .Accepts<string>("text/csv")
        .WithName("ImportHistory");
    }
}
