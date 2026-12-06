using System.Reflection;
using System.Text.RegularExpressions;

namespace OnCall.Data;

/// <summary>
/// Applies the numbered migration scripts embedded in this assembly (Migrations/NNNN_name.sql) that the database
/// has not seen yet, each in its own transaction, recording them in schema_version.
/// </summary>
public static partial class Migrator
{
    public sealed record Migration(int Version, string Name, string Sql);

    [GeneratedRegex(@"Migrations\.(\d{4})_([A-Za-z0-9_]+)\.sql$")]
    private static partial Regex ResourceName();

    public static IReadOnlyList<Migration> All()
    {
        var assembly = typeof(Migrator).Assembly;
        return assembly.GetManifestResourceNames()
            .Select(name => (name, match: ResourceName().Match(name)))
            .Where(x => x.match.Success)
            .Select(x => new Migration(int.Parse(x.match.Groups[1].Value), x.match.Groups[2].Value, Read(assembly, x.name)))
            .OrderBy(m => m.Version)
            .ToList();
    }

    /// <summary>Brings the database up to date. Returns the versions applied by this call.</summary>
    public static IReadOnlyList<int> Migrate(Db db)
    {
        using var s = db.Open();
        s.Execute("PRAGMA journal_mode = WAL;");
        s.Execute("""
            CREATE TABLE IF NOT EXISTS schema_version (
                version     INTEGER PRIMARY KEY,
                name        TEXT NOT NULL,
                applied_at  TEXT NOT NULL
            )
            """);
        var current = s.Scalar<long?>("SELECT MAX(version) FROM schema_version") ?? 0;

        // Foreign keys off while migrating (it can't change inside a transaction), so a migration can rebuild a
        // table that others reference; each migration's keys are checked before it commits.
        s.Execute("PRAGMA foreign_keys = OFF;");
        var applied = new List<int>();
        foreach (var m in All().Where(m => m.Version > current))
        {
            s.Begin();
            s.Execute(m.Sql);
            var broken = s.Scalar<long>("SELECT COUNT(*) FROM pragma_foreign_key_check");
            if (broken > 0)
                throw new InvalidOperationException($"Migration {m.Version:0000}_{m.Name} leaves {broken} broken foreign key reference(s).");
            s.Execute("INSERT INTO schema_version (version, name, applied_at) VALUES ($v, $n, $t)",
                ("$v", m.Version), ("$n", m.Name), ("$t", Dates.Now()));
            s.Commit();
            applied.Add(m.Version);
        }
        s.Execute("PRAGMA foreign_keys = ON;");
        return applied;
    }

    public static int CurrentVersion(Db db)
    {
        using var s = db.Open();
        return (int)(s.Scalar<long?>("SELECT MAX(version) FROM schema_version") ?? 0);
    }

    private static string Read(Assembly assembly, string resource)
    {
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
