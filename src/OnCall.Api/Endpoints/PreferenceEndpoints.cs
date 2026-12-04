using System.Security.Claims;
using OnCall.Data;

namespace OnCall.Api.Endpoints;

public sealed record PreferenceInput(int Value);

/// <summary>Date preferences (−3 Forbidden … +3 Must) and facility preferences (0 Cannot … 5).</summary>
public static class PreferenceEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/preferences").WithTags("Preferences");

        group.MapGet("/dates", (DateOnly from, DateOnly to, int? providerId, PreferenceStore s) =>
            TypedResults.Ok(s.DatePreferences(from, to, providerId))).WithName("ListDatePreferences");
        group.MapPut("/dates/{providerId:int}/{date}", (int providerId, DateOnly date, PreferenceInput input, PreferenceStore s, ClaimsPrincipal user) =>
        {
            s.SetDatePreference(providerId, date, input.Value, user.Identity?.Name ?? "admin");
            return TypedResults.NoContent();
        }).WithName("SetDatePreference");
        group.MapDelete("/dates/{providerId:int}/{date}", (int providerId, DateOnly date, PreferenceStore s) =>
        {
            s.ClearDatePreference(providerId, date);
            return TypedResults.NoContent();
        }).WithName("ClearDatePreference");

        group.MapGet("/facilities", (int? providerId, PreferenceStore s) => TypedResults.Ok(s.FacilityPreferences(providerId)))
            .WithName("ListFacilityPreferences");
        group.MapPut("/facilities/{providerId:int}/{facilityId:int}", (int providerId, int facilityId, PreferenceInput input, PreferenceStore s, ClaimsPrincipal user) =>
        {
            s.SetFacilityPreference(providerId, facilityId, input.Value, user.Identity?.Name ?? "admin");
            return TypedResults.NoContent();
        }).WithName("SetFacilityPreference");
        group.MapDelete("/facilities/{providerId:int}/{facilityId:int}", (int providerId, int facilityId, PreferenceStore s) =>
        {
            s.ClearFacilityPreference(providerId, facilityId);
            return TypedResults.NoContent();
        }).WithName("ClearFacilityPreference");
    }
}
