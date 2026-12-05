using OnCall.Data;

namespace OnCall.Data.Tests;

public class MigrationTests
{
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
}
