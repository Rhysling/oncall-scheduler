using Microsoft.Data.Sqlite;

namespace OnCall.Data.Tests;

/// <summary>A migrated oncall.db and admin.db in temporary files, deleted on dispose.</summary>
public sealed class TestDb : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"oncall-test-{Guid.NewGuid():N}.db");
    public string AdminPath => System.IO.Path.ChangeExtension(Path, ".admin.db");
    public Db Db { get; }
    public Db AdminDb { get; }

    public TestDb(bool migrate = true)
    {
        Db = Db.ForFile(Path);
        AdminDb = Db.ForFile(AdminPath);
        if (!migrate) return;
        Migrator.Migrate(Db);
        Migrator.Migrate(AdminDb, MigrationSet.Admin);
    }

    public ReferenceStore Reference => new(Db);
    public PreferenceStore Preferences => new(Db);
    public RuleStore Rules => new(Db);
    public SettingsStore Settings => new(Db);
    public ScheduleStore Schedules => new(Db);
    public CoverageStore Coverage => new(Db);
    public SolverRunStore Runs => new(Db);
    public UserStore Users => new(AdminDb);
    public SnapshotStore Snapshots => new(Db, AdminDb);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { Path, AdminPath })
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                if (File.Exists(file + suffix)) File.Delete(file + suffix);
    }
}
