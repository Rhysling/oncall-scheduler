using Microsoft.AspNetCore.Http.HttpResults;
using OnCall.Data;
using OnCall.Domain;

namespace OnCall.Api.Endpoints;

/// <param name="ShortName">2–12 characters, any case, unique among providers (ignoring case).</param>
/// <param name="NoBalancing">
/// No-balancing provider (NBTP): left out of balancing, assigned first and only where they prefer the date or the
/// facility (and dislike neither). Omitted = false.
/// </param>
public sealed record ProviderInput(string Name, string ShortName, string? Notes, bool NoBalancing = false);
/// <param name="Code">2–5 characters, unique among facilities (ignoring case).</param>
/// <param name="CoveredWithId">
/// The facility this one is covered with: on days no no-balancing provider covers it, the provider covering that
/// facility covers both. Omitted = none. One level only, and a facility can have only one facility covered with it.
/// </param>
/// <param name="WeekendWithId">
/// The facility this one is covered with on weekend days (Fri–Sun): unless a no-balancing provider covers this one, the
/// provider at that facility covers both when covering that facility alone (not also its "covered with" partner).
/// Omitted = none.
/// </param>
/// <param name="WeekendFallbackId">
/// On a weekend day the <paramref name="WeekendWithId"/> facility is closed, its provider also covers its partner, or
/// its provider can't cover this one, the provider at this facility covers both instead. Omitted = none;
/// needs <paramref name="WeekendWithId"/>.
/// </param>
public sealed record FacilityInput(string Name, string Code, DateOnly? ActiveFrom, DateOnly? ActiveTo, string? Notes, int? CoveredWithId = null,
    int? WeekendWithId = null, int? WeekendFallbackId = null);
public sealed record FtePeriodDto(DateOnly From, DateOnly? To, int FtePercent);
public sealed record HolidayInput(string Name);
public sealed record ClosureInput(string? Reason);

/// <summary>Providers, FTE periods, facilities, holidays and facility closures.</summary>
public static class ReferenceEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var providers = api.MapGroup("/providers").WithTags("Providers");
        providers.MapGet("/", (ReferenceStore s) => TypedResults.Ok(s.Providers())).WithName("ListProviders");
        providers.MapPost("/", (ProviderInput input, ReferenceStore s) =>
        {
            var id = s.AddProvider(input.Name, input.ShortName, input.Notes, input.NoBalancing);
            return TypedResults.Created($"/api/providers/{id}", s.Providers().Single(p => p.Id == id));
        }).WithName("AddProvider");
        providers.MapPut("/{id:int}", (int id, ProviderInput input, ReferenceStore s) =>
        {
            s.UpdateProvider(new ProviderRow(id, input.Name, input.ShortName, input.Notes, input.NoBalancing));
            return TypedResults.NoContent();
        }).WithName("UpdateProvider");
        providers.MapDelete("/{id:int}", (int id, ReferenceStore s) => { s.DeleteProvider(id); return TypedResults.NoContent(); })
            .WithName("DeleteProvider");

        providers.MapGet("/{id:int}/fte-periods", (int id, ReferenceStore s) =>
            TypedResults.Ok(s.FtePeriods(id).Select(p => new FtePeriodDto(p.From, p.To, p.FtePercent)).ToList()))
            .WithName("ListFtePeriods");
        providers.MapPut("/{id:int}/fte-periods", (int id, List<FtePeriodDto> periods, ReferenceStore s) =>
        {
            if (periods.Any(p => p.FtePercent is < 0 or > 100)) throw new ArgumentException("FTE must be 0–100%.");
            if (periods.Any(p => p.To < p.From)) throw new ArgumentException("An FTE period ends before it starts.");
            s.SetFtePeriods(id, periods.Select(p => new FtePeriod(id, p.From, p.To, p.FtePercent)));
            return TypedResults.NoContent();
        }).WithName("SetFtePeriods");

        var facilities = api.MapGroup("/facilities").WithTags("Facilities");
        facilities.MapGet("/", (ReferenceStore s) => TypedResults.Ok(s.Facilities())).WithName("ListFacilities");
        facilities.MapPost("/", (FacilityInput input, ReferenceStore s) =>
        {
            var id = s.AddFacility(input.Name, input.Code, input.ActiveFrom, input.ActiveTo, input.Notes, input.CoveredWithId, input.WeekendWithId, input.WeekendFallbackId);
            return TypedResults.Created($"/api/facilities/{id}", s.Facilities().Single(f => f.Id == id));
        }).WithName("AddFacility");
        facilities.MapPut("/{id:int}", (int id, FacilityInput input, ReferenceStore s) =>
        {
            s.UpdateFacility(new FacilityRow(id, input.Name, input.Code, input.ActiveFrom, input.ActiveTo, input.Notes, input.CoveredWithId, input.WeekendWithId, input.WeekendFallbackId));
            return TypedResults.NoContent();
        }).WithName("UpdateFacility");
        facilities.MapDelete("/{id:int}", (int id, ReferenceStore s) => { s.DeleteFacility(id); return TypedResults.NoContent(); })
            .WithName("DeleteFacility");

        facilities.MapGet("/closures", (DateOnly from, DateOnly to, ReferenceStore s) => TypedResults.Ok(s.Closures(from, to)))
            .WithName("ListClosures");
        facilities.MapPut("/{id:int}/closures/{date}", (int id, DateOnly date, ClosureInput input, ReferenceStore s) =>
        {
            s.SetClosure(id, date, input.Reason);
            return TypedResults.NoContent();
        }).WithName("SetClosure");
        facilities.MapDelete("/{id:int}/closures/{date}", (int id, DateOnly date, ReferenceStore s) =>
        {
            s.DeleteClosure(id, date);
            return TypedResults.NoContent();
        }).WithName("DeleteClosure");

        var holidays = api.MapGroup("/holidays").WithTags("Holidays");
        holidays.MapGet("/", (DateOnly from, DateOnly to, ReferenceStore s) => TypedResults.Ok(s.Holidays(from, to))).WithName("ListHolidays");
        holidays.MapPut("/{date}", (DateOnly date, HolidayInput input, ReferenceStore s) =>
        {
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                throw new ArgumentException($"{date:yyyy-MM-dd} is a {date.DayOfWeek}; enter the observed weekday instead.");
            s.SetHoliday(date, Required(input.Name, "Name"));
            return TypedResults.NoContent();
        }).WithName("SetHoliday");
        holidays.MapDelete("/{date}", (DateOnly date, ReferenceStore s) => { s.DeleteHoliday(date); return TypedResults.NoContent(); })
            .WithName("DeleteHoliday");
    }

    internal static string Required(string? value, string field) =>
        string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{field} is required.") : value.Trim();
}
