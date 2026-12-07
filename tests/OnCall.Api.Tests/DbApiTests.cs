using System.Net;
using System.Net.Http.Headers;
using Microsoft.Data.Sqlite;
using OnCall.Api.Auth;
using OnCall.Api.Endpoints;
using OnCall.Data;

namespace OnCall.Api.Tests;

public class DbApiTests
{
    private static async Task<List<string>> ProviderNames(HttpClient c) =>
        (await (await c.GetAsync("/api/providers")).Read<List<ProviderRow>>()).Select(p => p.Name).ToList();

    private static Task<HttpResponseMessage> AddProvider(HttpClient c, string name, string shortName) =>
        c.Post("/api/providers", new { name, shortName });

    [Fact]
    public async Task Take_list_download_restore_and_delete_snapshots()
    {
        using var factory = new ApiFactory();
        var admin = await factory.LoggedInClient();
        (await AddProvider(admin, "Adams", "ADA")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post("/api/db/snapshots", new NewSnapshotInput(" "))).StatusCode);
        var taken = await (await admin.Post("/api/db/snapshots", new NewSnapshotInput("Adams only"))).Read<SnapshotRow>();
        (await AddProvider(admin, "Baker", "BAK")).EnsureSuccessStatusCode();

        var file = await admin.GetAsync($"/api/db/snapshots/{taken.Id}/file");
        file.EnsureSuccessStatusCode();
        Assert.StartsWith($"oncall-snapshot-{taken.Id}-", file.Content.Headers.ContentDisposition!.FileNameStar);
        Assert.Equal("SQLite format 3\0"u8.ToArray(), (await file.Content.ReadAsByteArrayAsync())[..16]);

        var restored = await (await admin.PostAsync($"/api/db/snapshots/{taken.Id}/restore", null)).Read<RestoreResult>();
        Assert.Equal(["Adams"], await ProviderNames(admin));

        var list = await (await admin.GetAsync("/api/db/snapshots")).Read<List<SnapshotRow>>();
        Assert.Equal([(restored.AutoSnapshotId, $"Auto before restore of Id:{taken.Id}"), (taken.Id, "Adams only")],
            list.Select(s => (s.Id, s.Note)));

        // Still signed in: users aren't in the snapshot.
        Assert.Equal("admin", (await (await admin.GetAsync("/api/auth/me")).Read<CurrentUser>()).Username);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/db/snapshots/{taken.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/db/snapshots/{taken.Id}/restore", null)).StatusCode);
        Assert.Single(await (await admin.GetAsync("/api/db/snapshots")).Read<List<SnapshotRow>>());
    }

    [Fact]
    public async Task Upload_a_downloaded_database_as_a_snapshot()
    {
        using var factory = new ApiFactory();
        var admin = await factory.LoggedInClient();
        (await AddProvider(admin, "Adams", "ADA")).EnsureSuccessStatusCode();
        var live = await admin.GetAsync("/api/db/files/oncall.db");
        live.EnsureSuccessStatusCode();
        var bytes = await live.Content.ReadAsByteArrayAsync();

        var upload = await Upload(admin, bytes, "From my laptop");
        Assert.Equal("From my laptop", upload.Note);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadResponse(admin, bytes, "")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadResponse(admin, "nope"u8.ToArray(), "Text")).StatusCode);
        var adminDb = await (await admin.GetAsync("/api/db/files/admin.db")).Content.ReadAsByteArrayAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadResponse(admin, adminDb, "Wrong file")).StatusCode);

        (await AddProvider(admin, "Baker", "BAK")).EnsureSuccessStatusCode();
        (await admin.PostAsync($"/api/db/snapshots/{upload.Id}/restore", null)).EnsureSuccessStatusCode();
        Assert.Equal(["Adams"], await ProviderNames(admin));
    }

    [Fact]
    public async Task Providers_cannot_use_the_db_endpoints()
    {
        using var factory = new ApiFactory();
        var admin = await factory.LoggedInClient();
        (await admin.Post("/api/users", new NewUserInput("pat", "Pat", null, null, UserRole.Provider, "provider-pass"))).EnsureSuccessStatusCode();
        var pat = await factory.LoggedInClient("pat", "provider-pass");
        Assert.Equal(HttpStatusCode.Forbidden, (await pat.GetAsync("/api/db/snapshots")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await pat.GetAsync("/api/db/files/admin.db")).StatusCode);
    }

    [Fact]
    public async Task Startup_snapshots_an_older_database_then_moves_its_users_to_admin_db()
    {
        using var factory = new ApiFactory();
        // An oncall.db at version 9 with its users, as in production before this change.
        var db = Db.ForFile(factory.DbPath);
        using (var s = db.Open())
        {
            s.Execute("CREATE TABLE schema_version (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)");
            foreach (var m in Migrator.All().Where(m => m.Version <= 9))
            {
                s.Execute(m.Sql);
                s.Execute("INSERT INTO schema_version VALUES ($v, $n, '2026-12-01T00:00:00Z')", ("$v", m.Version), ("$n", m.Name));
            }
            s.Execute("INSERT INTO app_user (username, name, role, password_hash, security_stamp) VALUES ('ann', 'Ann', 'Admin', $h, 'x')",
                ("$h", PasswordHash.Create("ann-password")));
        }
        SqliteConnection.ClearAllPools();

        var ann = await factory.LoggedInClient("ann", "ann-password");

        var users = await (await ann.GetAsync("/api/users")).Read<List<UserRow>>();
        Assert.Equal(["ann"], users.Select(u => u.Username)); // no bootstrap admin: there were users
        var snapshot = Assert.Single(await (await ann.GetAsync("/api/db/snapshots")).Read<List<SnapshotRow>>());
        Assert.Equal($"Auto before migration to v{Migrator.LatestVersion()}", snapshot.Note);
        var info = await (await ann.GetAsync("/api/db")).Read<DbInfo>();
        Assert.Equal(Migrator.LatestVersion(), info.OnCallVersion);
    }

    private static async Task<SnapshotRow> Upload(HttpClient c, byte[] file, string note) =>
        await (await UploadResponse(c, file, note)).Read<SnapshotRow>();

    private static Task<HttpResponseMessage> UploadResponse(HttpClient c, byte[] file, string note)
    {
        var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", "oncall.db");
        form.Add(new StringContent(note), "note");
        return c.PostAsync("/api/db/snapshots/upload", form);
    }
}
