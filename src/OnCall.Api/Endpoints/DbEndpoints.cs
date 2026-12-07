using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using OnCall.Data;

namespace OnCall.Api.Endpoints;

public sealed record NewSnapshotInput(string Note);

/// <param name="AutoSnapshotId">The snapshot of the live database saved just before the restore.</param>
public sealed record RestoreResult(int RestoredId, int AutoSnapshotId);

/// <summary>The two databases, for the Db page. Sizes include changes not yet checkpointed from the -wal.</summary>
/// <param name="OnCallVersion">oncall.db's schema version.</param>
public sealed record DbInfo(long OnCallSize, long AdminSize, int OnCallVersion);

/// <summary>admin.db, as registered for DI (the plain <see cref="Db"/> is oncall.db).</summary>
public sealed record AdminDb(Db Db);

/// <summary>
/// Snapshots of oncall.db (list, take, upload, download, delete, restore) and downloads of the live oncall.db and
/// admin.db. Administrators only, like the rest of /api. Kept out of <see cref="DbGate"/>'s shared side: a restore
/// enters the gate alone.
/// </summary>
public static class DbEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/db").WithTags("Db");

        group.MapGet("/", (Db oncall, AdminDb admin) =>
            TypedResults.Ok(new DbInfo(Size(oncall), Size(admin.Db), Migrator.CurrentVersion(oncall)))).WithName("GetDbInfo");

        group.MapGet("/snapshots", (SnapshotStore s) => TypedResults.Ok(s.Snapshots())).WithName("ListSnapshots");

        group.MapPost("/snapshots", (NewSnapshotInput input, SnapshotStore s) =>
        {
            var id = s.Take(input.Note);
            return TypedResults.Created($"/api/db/snapshots/{id}", s.Snapshot(id));
        }).WithName("TakeSnapshot");

        // A downloaded snapshot or oncall.db, saved as a new snapshot (restore it from the list).
        group.MapPost("/snapshots/upload", async (IFormFile file, [Microsoft.AspNetCore.Mvc.FromForm] string note, SnapshotStore s) =>
        {
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer);
            var id = s.Add(note, buffer.ToArray());
            return TypedResults.Created($"/api/db/snapshots/{id}", s.Snapshot(id));
        }).WithName("UploadSnapshot").DisableAntiforgery(); // the auth cookie is SameSite=Strict

        group.MapGet("/snapshots/{id:int}/file", (int id, SnapshotStore s) =>
        {
            var snapshot = s.Snapshot(id);
            return TypedResults.File(s.File(id), "application/vnd.sqlite3",
                $"oncall-snapshot-{id}-{Stamp(DateTime.Parse(snapshot.Taken, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal))}.db");
        }).WithName("DownloadSnapshot");

        group.MapDelete("/snapshots/{id:int}", (int id, SnapshotStore s) =>
        {
            s.Delete(id);
            return TypedResults.NoContent();
        }).WithName("DeleteSnapshot");

        group.MapPost("/snapshots/{id:int}/restore", async (int id, SnapshotStore s, DbGate gate, CancellationToken cancel) =>
        {
            s.Snapshot(id); // 404 before waiting on the gate
            using (await gate.EnterExclusive(DbGate.ExclusiveTimeout, cancel))
                return TypedResults.Ok(new RestoreResult(id, s.Restore(id)));
        }).WithName("RestoreSnapshot");

        group.MapGet("/files/oncall.db", (Db oncall) => Download(oncall, "oncall")).WithName("DownloadOnCallDb");
        group.MapGet("/files/admin.db", (AdminDb admin) => Download(admin.Db, "admin")).WithName("DownloadAdminDb");
    }

    /// <summary>A consistent copy of a live database, deleted once sent.</summary>
    private static FileStreamHttpResult Download(Db db, string name)
    {
        var path = SnapshotStore.CopyOf(db);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete, 64 * 1024, FileOptions.DeleteOnClose);
        return TypedResults.File(stream, "application/vnd.sqlite3", $"{name}-{Stamp(DateTime.UtcNow)}.db");
    }

    private static string Stamp(DateTime utc) => utc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "Z";

    /// <summary>The database's size including changes still in its -wal: about the size of a copy.</summary>
    private static long Size(Db db)
    {
        using var s = db.Open();
        return s.Scalar<long>("PRAGMA page_count") * s.Scalar<long>("PRAGMA page_size");
    }
}
