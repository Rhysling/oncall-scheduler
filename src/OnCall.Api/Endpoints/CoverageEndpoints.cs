using System.Security.Claims;
using OnCall.Data;

namespace OnCall.Api.Endpoints;

/// <summary>
/// A history import: every row checked (<see cref="Errors"/>, by line; <see cref="Warnings"/> are imported as they
/// are: a provider at two facilities on a day that aren't linked), and what it does to each month: its history
/// schedule (null if the import creates it), rows added (a row already recorded is skipped), and the facility-days
/// still missing a provider once the rows are in. A dry run reports the same without importing; so does an import
/// with errors, which imports nothing.
/// </summary>
public sealed record ImportResult(bool DryRun, int Rows, int Imported, DateOnly? From, DateOnly? To, IReadOnlyList<CsvError> Errors,
    DateOnly? HistoryStartSetTo, IReadOnlyList<ImportMonthDto> Months, IReadOnlyList<CsvError> Warnings);

public sealed record ImportMonthDto(int Year, int Month, int? ScheduleId, int Added, IReadOnlyList<FacilityDay> MissingDays);

/// <summary>History import, and the coverage of record (each month's published or history schedule).</summary>
public static class CoverageEndpoints
{
    private const long MaxImportBytes = 5 * 1024 * 1024;

    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/coverage").WithTags("Coverage");

        group.MapGet("/", (DateOnly from, DateOnly to, CoverageStore s) => TypedResults.Ok(s.CoverageOfRecord(from, to)))
            .WithName("CoverageOfRecord");

        // History import: CSV in the request body (text/csv). All or nothing: any error and nothing is imported.
        group.MapPost("/import", async (HttpRequest request, bool? dryRun, ScheduleStore schedules, ScheduleService service,
            ReferenceStore reference, SettingsStore settings, TimeProvider time, ClaimsPrincipal user) =>
        {
            if (request.ContentLength > MaxImportBytes) throw new ArgumentException("The file is larger than 5 MB.");
            using var reader = new StreamReader(request.Body);
            var text = await reader.ReadToEndAsync();

            var providerRows = reference.Providers();
            var facilityRows = reference.Facilities();
            var hostOf = facilityRows.Where(f => f.CoveredWithId is not null).ToDictionary(f => f.Id, f => f.CoveredWithId!.Value);
            var today = time.Today();
            var lastDay = new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(-1);
            var (rows, errors) = HistoryCsv.Parse(text,
                providerRows.Select(p => (p.Id, p.Name, p.ShortName)).ToList(),
                facilityRows.Select(f => (f.Id, f.Name, f.Code)).ToList(), lastDay);

            // The schedule of record of each month the file touches.
            var ofRecord = rows.Select(r => (r.Assignment.Date.Year, r.Assignment.Date.Month)).Distinct()
                .Select(m => (Month: m, Schedule: schedules.GetOfRecord(m.Year, m.Month)))
                .ToDictionary(x => x.Month, x => x.Schedule);
            var history = ofRecord.Values.Where(d => d?.Schedule.Status == ScheduleStatus.History).SelectMany(d => d!.Assignments).ToList();
            var published = ofRecord.Where(x => x.Value?.Schedule.Status == ScheduleStatus.Published).Select(x => x.Key).ToHashSet();
            var (recordErrors, warnings) = HistoryCsv.Check(rows, history, published, hostOf,
                providerRows.ToDictionary(p => p.Id, p => p.Name), facilityRows.ToDictionary(f => f.Id, f => f.Code));
            errors.AddRange(recordErrors);
            errors = errors.OrderBy(e => e.Line).ToList();

            DateOnly? from = rows.Count > 0 ? rows.Min(r => r.Assignment.Date) : null;
            DateOnly? to = rows.Count > 0 ? rows.Max(r => r.Assignment.Date) : null;
            var recorded = history.Select(a => (a.FacilityId, a.Date)).ToHashSet();
            var months = rows.GroupBy(r => (r.Assignment.Date.Year, r.Assignment.Date.Month)).OrderBy(g => g.Key)
                .Select(g =>
                {
                    var existing = ofRecord[g.Key];
                    var added = g.Count(r => !recorded.Contains((r.Assignment.FacilityId, r.Assignment.Date)));
                    var after = (existing?.Schedule.Status == ScheduleStatus.History ? existing.Assignments : [])
                        .Concat(g.Select(r => r.Assignment));
                    return new ImportMonthDto(g.Key.Year, g.Key.Month, existing?.Schedule.Id, added,
                        service.MissingDays(g.Key.Year, g.Key.Month, after));
                })
                .ToList();

            if (errors.Count > 0 || dryRun == true)
                return TypedResults.Ok(new ImportResult(dryRun == true, rows.Count, 0, from, to, errors, null, months, warnings));

            var imported = schedules.ImportHistory(rows.Select(r => r.Assignment), user.Identity?.Name ?? "admin");
            months = months.Select(m => m with { ScheduleId = imported.Single(i => (i.Year, i.Month) == (m.Year, m.Month)).ScheduleId }).ToList();
            // Balancing windows shouldn't reach back before imported history starts.
            DateOnly? historyStart = null;
            if (from is { } first && settings.HistoryStartsOn() is null)
            {
                historyStart = new DateOnly(first.Year, first.Month, 1);
                settings.SetHistoryStartsOn(historyStart);
            }
            return TypedResults.Ok(new ImportResult(false, rows.Count, imported.Sum(i => i.Added), from, to, [], historyStart, months, warnings));
        })
        .Accepts<string>("text/csv")
        .WithName("ImportHistory");
    }
}

public static class TimeProviderExtensions
{
    /// <summary>Today, in the server's time zone: what "the current month" is measured by.</summary>
    public static DateOnly Today(this TimeProvider time) => DateOnly.FromDateTime(time.GetLocalNow().DateTime);
}
