using OnCall.Data;

namespace OnCall.Data.Tests;

public class MigrationTests
{
    [Fact]
    public void Migrate_puts_the_database_in_WAL_mode()
    {
        // WAL in development and production alike (Litestream requires it on Fly.io).
        using var t = new TestDb(migrate: false);

        Migrator.Migrate(t.Db);

        using var check = t.Db.Open();
        Assert.Equal("wal", check.Scalar<string>("PRAGMA journal_mode"));
    }

    [Fact]
    public void Entity_codes_migration_gives_existing_rows_unique_codes()
    {
        // A database at version 1, with rows from before codes existed.
        using var t = new TestDb(migrate: false);
        using (var s = t.Db.Open())
        {
            s.Execute("CREATE TABLE schema_version (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)");
            s.Execute(Migrator.All().Single(m => m.Version == 1).Sql);
            s.Execute("INSERT INTO schema_version VALUES (1, 'initial', '2026-12-01T00:00:00Z')");
            s.Execute("INSERT INTO provider (name) VALUES ('Adams'), ('Adamson'), ('Smith, Jane'), ('J'), ('Baker')");
            s.Execute("INSERT INTO facility (name) VALUES ('North'), ('St. Mary')");
        }

        Assert.Contains(2, Migrator.Migrate(t.Db));

        Assert.Equal(
            [("Adams", "P1"), ("Adamson", "P2"), ("Baker", "BAK"), ("J", "P4"), ("Smith, Jane", "SMI")],
            t.Reference.Providers().Select(p => (p.Name, p.ShortName)));
        Assert.Equal([("North", "NOR"), ("St. Mary", "STM")], t.Reference.Facilities().Select(f => (f.Name, f.Code)));
    }

    [Fact]
    public void Upper_case_codes_migration_converts_existing_lower_case_codes()
    {
        // A database at version 2, where lower-case codes were still allowed.
        using var t = new TestDb(migrate: false);
        using (var s = t.Db.Open())
        {
            s.Execute("CREATE TABLE schema_version (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)");
            foreach (var m in Migrator.All().Where(m => m.Version <= 2))
            {
                s.Execute(m.Sql);
                s.Execute("INSERT INTO schema_version VALUES ($v, $n, '2026-12-01T00:00:00Z')", ("$v", m.Version), ("$n", m.Name));
            }
            s.Execute("INSERT INTO provider (name, code) VALUES ('Lopes', 'Ls'), ('Baker', 'BAK')");
            s.Execute("INSERT INTO facility (name, code) VALUES ('North', 'nw1')");
        }

        Assert.Contains(3, Migrator.Migrate(t.Db));

        Assert.Equal([("Baker", "BAK"), ("Lopes", "LS")], t.Reference.Providers().Select(p => (p.Name, p.ShortName)));
        Assert.Equal("NW1", t.Reference.Facilities().Single().Code);
    }

    [Fact]
    public void Provider_short_name_migration_keeps_existing_codes_and_allows_mixed_case()
    {
        // A database at version 4, where providers had upper-case codes of 2–5 characters.
        using var t = new TestDb(migrate: false);
        using (var s = t.Db.Open())
        {
            s.Execute("CREATE TABLE schema_version (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)");
            foreach (var m in Migrator.All().Where(m => m.Version <= 4))
            {
                s.Execute(m.Sql);
                s.Execute("INSERT INTO schema_version VALUES ($v, $n, '2026-12-01T00:00:00Z')", ("$v", m.Version), ("$n", m.Name));
            }
            s.Execute("INSERT INTO provider (name, code) VALUES ('Baker', 'BAK'), ('Lopes', 'LS')");
            s.Execute("INSERT INTO facility (name, code) VALUES ('North', 'NW1')");
        }

        Assert.Contains(5, Migrator.Migrate(t.Db));

        Assert.Equal([("Baker", "BAK"), ("Lopes", "LS")], t.Reference.Providers().Select(p => (p.Name, p.ShortName)));
        var baker = t.Reference.Providers().First();
        t.Reference.UpdateProvider(baker with { ShortName = "Dr. Baker" });
        Assert.Equal("Dr. Baker", t.Reference.Providers().First().ShortName);
        Assert.Throws<DuplicateValueException>(() => t.Reference.AddProvider("Lopez", "ls"));

        // Facility codes are unchanged: still upper case only.
        using var s2 = t.Db.Open();
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => s2.Execute("UPDATE facility SET code = 'Nw1'"));
    }

    /// <summary>A database at the given version, with the setup statements run on it.</summary>
    private static TestDb AtVersion(int version, params string[] setup)
    {
        var t = new TestDb(migrate: false);
        using var s = t.Db.Open();
        s.Execute("CREATE TABLE schema_version (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)");
        foreach (var m in Migrator.All().Where(m => m.Version <= version))
        {
            s.Execute(m.Sql);
            s.Execute("INSERT INTO schema_version VALUES ($v, $n, '2026-12-01T00:00:00Z')", ("$v", m.Version), ("$n", m.Name));
        }
        foreach (var sql in setup) s.Execute(sql);
        return t;
    }

    [Fact]
    public void History_migration_turns_imported_coverage_into_history_schedules_and_keeps_schedules_and_audit()
    {
        using var t = AtVersion(6,
            "INSERT INTO provider (name, short_name) VALUES ('Alpha', 'ALP'), ('Bravo', 'BRA')",
            "INSERT INTO facility (name, code) VALUES ('North', 'NOR')",
            "INSERT INTO actual_coverage (facility_id, date, provider_id, source) VALUES (1, '2026-01-01', 1, 'import'), (1, '2026-01-02', 2, 'import'), (1, '2026-02-01', 1, 'import')",
            "INSERT INTO schedule (year, month, status, published_at) VALUES (2026, 3, 'Published', '2026-02-20T00:00:00Z')",
            "INSERT INTO schedule (year, month) VALUES (2026, 3)",
            "INSERT INTO schedule_assignment (schedule_id, facility_id, date, provider_id) VALUES (1, 1, '2026-03-01', 1), (2, 1, '2026-03-01', 2)",
            "INSERT INTO assignment_change (schedule_id, facility_id, date, field, old_provider_id, new_provider_id, changed_by) VALUES (1, 1, '2026-03-01', 'provider', 2, 1, 'admin')");

        Assert.Contains(7, Migrator.Migrate(t.Db));

        var schedules = t.Schedules.List();
        Assert.Equal([(2026, 1, ScheduleStatus.History), (2026, 2, ScheduleStatus.History), (2026, 3, ScheduleStatus.Published), (2026, 3, ScheduleStatus.Draft)],
            schedules.Select(x => (x.Year, x.Month, x.Status)).OrderBy(x => x.Month).ThenBy(x => x.Status != ScheduleStatus.Published));
        var january = schedules.Single(x => x.Month == 1);
        Assert.Equal(2, t.Schedules.Get(january.Id)!.Slots.Count);
        Assert.Equal("import", Assert.Single(t.Schedules.AuditTrail(january.Id)).Field);
        Assert.Equal("provider", Assert.Single(t.Schedules.AuditTrail(1)).Field);
        Assert.Equal(4, t.Coverage.CoverageOfRecord(new(2026, 1, 1), new(2026, 3, 31)).Count); // history + published, not the draft

        using var s = t.Db.Open();
        Assert.Equal(0L, s.Scalar<long>("SELECT COUNT(*) FROM sqlite_schema WHERE name = 'actual_coverage'"));
        Assert.Equal(0L, s.Scalar<long>("SELECT COUNT(*) FROM pragma_foreign_key_check"));
        Assert.Equal(1L, s.Scalar<long>("PRAGMA foreign_keys")); // on again for ordinary sessions
    }

    [Fact]
    public void History_migration_stops_when_imported_coverage_overlaps_a_published_schedule()
    {
        using var t = AtVersion(6,
            "INSERT INTO provider (name, short_name) VALUES ('Alpha', 'ALP')",
            "INSERT INTO facility (name, code) VALUES ('North', 'NOR')",
            "INSERT INTO schedule (year, month, status, published_at) VALUES (2026, 1, 'Published', '2026-01-01T00:00:00Z')",
            "INSERT INTO actual_coverage (facility_id, date, provider_id) VALUES (1, '2026-01-05', 1)");

        var error = Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => Migrator.Migrate(t.Db));
        Assert.Contains("actual_coverage_overlaps_a_published_schedule", error.Message);
        Assert.Equal(6, Migrator.CurrentVersion(t.Db)); // rolled back
    }
}
