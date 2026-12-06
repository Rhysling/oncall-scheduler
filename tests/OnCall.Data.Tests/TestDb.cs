using Microsoft.Data.Sqlite;

namespace OnCall.Data.Tests;

/// <summary>A migrated database in a temporary file, deleted on dispose.</summary>
public sealed class TestDb : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"oncall-test-{Guid.NewGuid():N}.db");
    public Db Db { get; }

    public TestDb(bool migrate = true)
    {
        Db = Db.ForFile(Path);
        if (migrate) Migrator.Migrate(Db);
    }

    public ReferenceStore Reference => new(Db);
    public PreferenceStore Preferences => new(Db);
    public RuleStore Rules => new(Db);
    public SettingsStore Settings => new(Db);
    public ScheduleStore Schedules => new(Db);
    public CoverageStore Coverage => new(Db);
    public SolverRunStore Runs => new(Db);
    public UserStore Users => new(Db);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            if (File.Exists(Path + suffix)) File.Delete(Path + suffix);
    }
}
