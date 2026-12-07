using Microsoft.Data.Sqlite;

namespace OnCall.Data.Tests;

public class SnapshotStoreTests
{
    private static List<string> Providers(TestDb t) => t.Reference.Providers().Select(p => p.Name).ToList();

    /// <summary>A file holding a copy of the snapshot, deleted by the caller.</summary>
    private static string ToFile(byte[] data)
    {
        var path = Path.Combine(Path.GetTempPath(), $"oncall-snapshot-test-{Guid.NewGuid():N}.db");
        File.WriteAllBytes(path, data);
        return path;
    }

    private static void DeleteFile(string path)
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            if (File.Exists(path + suffix)) File.Delete(path + suffix);
    }

    [Fact]
    public void Takes_snapshots_listed_newest_first_with_a_restorable_file()
    {
        using var t = new TestDb();
        t.Reference.AddProvider("Adams", "ADA");
        var first = t.Snapshots.Take("  Before the 2027 import  ");
        var second = t.Snapshots.Take("Second");

        var list = t.Snapshots.Snapshots();
        Assert.Equal([(second, "Second"), (first, "Before the 2027 import")], list.Select(s => (s.Id, s.Note)));
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", list[0].Taken);
        Assert.True(list[0].Size > 0);

        var path = ToFile(t.Snapshots.File(first));
        try
        {
            SnapshotStore.Check(path);
            Assert.Equal(["Adams"], Providers(new TestDbView(path)));
        }
        finally { DeleteFile(path); }
    }

    [Fact]
    public void A_note_is_required()
    {
        using var t = new TestDb();
        Assert.Throws<ArgumentException>(() => t.Snapshots.Take("  "));
        Assert.Empty(t.Snapshots.Snapshots());
    }

    [Fact]
    public void Restore_puts_the_snapshot_back_after_saving_the_live_database()
    {
        using var t = new TestDb();
        t.Reference.AddProvider("Adams", "ADA");
        var id = t.Snapshots.Take("Adams only");
        t.Reference.AddProvider("Baker", "BAK");

        // A reader holding a transaction open, as Litestream does, doesn't stop the restore.
        using var reader = new SqliteConnection(t.Db.ConnectionString);
        reader.Open();
        using var read = reader.BeginTransaction(deferred: true);
        using (var cmd = reader.CreateCommand())
        {
            cmd.Transaction = read;
            cmd.CommandText = "SELECT COUNT(*) FROM provider";
            Assert.Equal(2L, cmd.ExecuteScalar());
        }

        var auto = t.Snapshots.Restore(id);

        Assert.Equal(["Adams"], Providers(t));
        Assert.Equal($"Auto before restore of Id:{id}", t.Snapshots.Snapshot(auto).Note);
        using var s = t.Db.Open();
        Assert.Equal("wal", s.Scalar<string>("PRAGMA journal_mode"));
        Assert.Equal(Migrator.LatestVersion(), Migrator.CurrentVersion(s));

        // The automatic snapshot holds what was live.
        t.Snapshots.Restore(auto);
        Assert.Equal(["Adams", "Baker"], Providers(t));
    }

    [Fact]
    public void Restore_keeps_the_live_databases_Litestream_tables()
    {
        using var t = new TestDb();
        var id = t.Snapshots.Take("No Litestream tables");
        using (var s = t.Db.Open())
        {
            s.Execute("CREATE TABLE _litestream_seq (id INTEGER PRIMARY KEY, seq INTEGER)");
            s.Execute("INSERT INTO _litestream_seq VALUES (1, 42)");
        }

        t.Snapshots.Restore(id);

        using var check = t.Db.Open();
        Assert.Equal(42, check.Scalar<long>("SELECT seq FROM _litestream_seq WHERE id = 1"));
    }

    [Fact]
    public void Restoring_an_older_snapshot_migrates_it_and_leaves_users_alone()
    {
        using var t = new TestDb();
        t.Users.Add(new UserInput("ann", "Ann", null, null, UserRole.Admin), "current-hash");

        // An oncall.db from before users moved to admin.db, with an old user in it.
        using var old = new TestDb(migrate: false);
        using (var s = old.Db.Open())
        {
            s.Execute("CREATE TABLE schema_version (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)");
            foreach (var m in Migrator.All().Where(m => m.Version <= 9))
            {
                s.Execute(m.Sql);
                s.Execute("INSERT INTO schema_version VALUES ($v, $n, '2026-12-01T00:00:00Z')", ("$v", m.Version), ("$n", m.Name));
            }
            s.Execute("INSERT INTO app_user (username, name, role, password_hash, security_stamp) VALUES ('old', 'Old', 'Admin', 'old-hash', 'x')");
            s.Execute("INSERT INTO provider (name, short_name) VALUES ('Old provider', 'OLD')");
        }
        var copy = SnapshotStore.CopyOf(old.Db);
        int id;
        try { id = t.Snapshots.Add("Uploaded", File.ReadAllBytes(copy)); }
        finally { DeleteFile(copy); }

        t.Snapshots.Restore(id);

        Assert.Equal(["Old provider"], Providers(t));
        Assert.Equal(Migrator.LatestVersion(), Migrator.CurrentVersion(t.Db));
        using (var s = t.Db.Open())
            Assert.Equal(0, s.Scalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE name = 'app_user'"));
        Assert.Equal(["ann"], t.Users.Users().Select(u => u.Username));
    }

    [Fact]
    public void Upload_refuses_files_that_are_not_an_oncall_database_it_can_restore()
    {
        using var t = new TestDb();

        Assert.Throws<ArgumentException>(() => t.Snapshots.Add("Empty", []));
        Assert.Throws<InvalidDataException>(() => t.Snapshots.Add("Text", "not a database at all, just some text"u8.ToArray()));

        var admin = SnapshotStore.CopyOf(t.AdminDb);
        try { Assert.Throws<InvalidDataException>(() => t.Snapshots.Add("admin.db", File.ReadAllBytes(admin))); }
        finally { DeleteFile(admin); }

        using (var s = t.Db.Open())
            s.Execute("INSERT INTO schema_version VALUES (999, 'future', '2030-01-01T00:00:00Z')");
        var newer = SnapshotStore.CopyOf(t.Db);
        try
        {
            var e = Assert.Throws<InvalidDataException>(() => t.Snapshots.Add("From the future", File.ReadAllBytes(newer)));
            Assert.Contains("999", e.Message);
        }
        finally { DeleteFile(newer); }

        Assert.Empty(t.Snapshots.Snapshots());
    }

    [Fact]
    public void Deleted_snapshot_ids_are_not_reused()
    {
        using var t = new TestDb();
        var first = t.Snapshots.Take("One");
        var second = t.Snapshots.Take("Two");
        t.Snapshots.Delete(second);
        Assert.Throws<KeyNotFoundException>(() => t.Snapshots.Delete(second));

        var third = t.Snapshots.Take("Three");

        Assert.Equal([third, first], t.Snapshots.Snapshots().Select(s => s.Id));
        Assert.True(third > second);
    }

    /// <summary>Read access to a database file that isn't a <see cref="TestDb"/>.</summary>
    private sealed class TestDbView(string path)
    {
        public ReferenceStore Reference { get; } = new(Db.ForFile(path));
    }

    private static List<string> Providers(TestDbView v) => v.Reference.Providers().Select(p => p.Name).ToList();
}
