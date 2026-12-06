using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using OnCall.Data;

namespace OnCall.Api.Endpoints;

public sealed record GenerateRequest(int Year, int Month, double? TimeLimitSeconds);
public sealed record ResolveRequest(double? TimeLimitSeconds);
public sealed record SlotInput(int? ProviderId, string? Reason);
public sealed record BackupInput(int? BackupProviderId, string? Reason);
public sealed record PinInput(bool Pinned);
public sealed record NameInput(string? Name);
public sealed record ReasonInput(string? Reason);

/// <summary>
/// Schedules: generate, re-solve, view with score, edit (each edit returns the re-scored schedule), publish, move to
/// history, audit trail, and solver runs.
/// </summary>
public static class ScheduleEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/schedules").WithTags("Schedules");

        group.MapGet("/", (int? year, int? month, ScheduleStore s) => TypedResults.Ok(s.List(year, month))).WithName("ListSchedules");
        group.MapGet("/{id:int}", (int id, ScheduleService svc) => TypedResults.Ok(svc.Detail(id))).WithName("GetSchedule");

        group.MapPost("/generate", async (GenerateRequest input, ScheduleService svc) =>
            TypedResults.Ok(await svc.Solve(input.Year, input.Month, input.TimeLimitSeconds))).WithName("GenerateSchedule");
        group.MapPost("/{id:int}/resolve", async (int id, ResolveRequest input, ScheduleService svc) =>
            TypedResults.Ok(await svc.Solve(0, 0, input.TimeLimitSeconds, fromScheduleId: id))).WithName("ResolveSchedule");

        group.MapPut("/{id:int}/slots/{facilityId:int}/{date}", (int id, int facilityId, DateOnly date, SlotInput input,
            ScheduleStore s, ScheduleService svc, ClaimsPrincipal user) =>
        {
            s.SetProvider(id, facilityId, date, input.ProviderId, user.Identity?.Name ?? "admin", input.Reason);
            return TypedResults.Ok(svc.Detail(id));
        }).WithName("SetSlotProvider");
        group.MapPut("/{id:int}/slots/{facilityId:int}/{date}/backup", (int id, int facilityId, DateOnly date, BackupInput input,
            ScheduleStore s, ScheduleService svc, ClaimsPrincipal user) =>
        {
            s.SetBackup(id, facilityId, date, input.BackupProviderId, user.Identity?.Name ?? "admin", input.Reason);
            return TypedResults.Ok(svc.Detail(id));
        }).WithName("SetSlotBackup");
        group.MapPut("/{id:int}/slots/{facilityId:int}/{date}/pinned", (int id, int facilityId, DateOnly date, PinInput input,
            ScheduleStore s) =>
        {
            s.SetPinned(id, facilityId, date, input.Pinned);
            return TypedResults.NoContent();
        }).WithName("SetSlotPinned");

        group.MapPost("/{id:int}/publish", (int id, ScheduleStore s, ScheduleService svc) =>
        {
            s.Publish(id);
            return TypedResults.Ok(svc.Detail(id));
        }).WithName("PublishSchedule");
        group.MapPost("/{id:int}/history", (int id, ReasonInput input, ScheduleStore s, ScheduleService svc, TimeProvider time,
            ClaimsPrincipal user) =>
        {
            s.MoveToHistory(id, time.Today(), user.Identity?.Name ?? "admin", input.Reason);
            return TypedResults.Ok(svc.Detail(id));
        }).WithName("MoveScheduleToHistory");
        group.MapPost("/{id:int}/copy", (int id, NameInput input, ScheduleStore s) =>
        {
            var copy = s.CopyAsDraft(id, input.Name);
            return TypedResults.Created($"/api/schedules/{copy}", s.List().Single(x => x.Id == copy));
        }).WithName("CopySchedule");
        group.MapPut("/{id:int}/name", (int id, NameInput input, ScheduleStore s) =>
        {
            s.Rename(id, input.Name);
            return TypedResults.NoContent();
        }).WithName("RenameSchedule");
        group.MapDelete("/{id:int}", (int id, ScheduleStore s) => { s.DeleteDraft(id); return TypedResults.NoContent(); })
            .WithName("DeleteSchedule");
        group.MapGet("/{id:int}/audit", (int id, ScheduleStore s) => TypedResults.Ok(s.AuditTrail(id))).WithName("GetAuditTrail");

        var runs = api.MapGroup("/solver-runs").WithTags("Schedules");
        runs.MapGet("/", (int year, int month, SolverRunStore s) =>
            TypedResults.Ok(s.List(year, month).Select(r => r with { InputSnapshotJson = "" }).ToList())).WithName("ListSolverRuns");
        runs.MapGet("/{id:int}", Results<Ok<SolverRunRow>, NotFound> (int id, SolverRunStore s) =>
            s.Get(id) is { } run ? TypedResults.Ok(run) : TypedResults.NotFound()).WithName("GetSolverRun");
    }
}
