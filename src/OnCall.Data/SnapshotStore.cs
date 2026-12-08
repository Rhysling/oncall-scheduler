using Microsoft.Data.Sqlite;

namespace OnCall.Data;

/// <summary>A snapshot as listed: the file itself is fetched separately. Taken is UTC, to the second.</summary>
public sealed record SnapshotRow(int Id, string Taken, string Note, long Size);

/// <summary>
/// Snapshots of oncall.db, kept in admin.db: take, upload, download, delete, restore. Copies of a live database are
/// made with VACUUM INTO (one consistent, compact file without a -wal, while the app keeps running). A restore
/// writes the snapshot's pages into the live oncall.db through SQLite's backup API instead of replacing the file,
/// so open connections stay valid and Litestream sees an ordinary write. The caller keeps other requests out of
/// oncall.db while a restore runs.
/// </summary>
public sealed class SnapshotStore(Db oncallDb, Db adminDb)
{
    /// <summary>One snapshot operation at a time (taking, adding, deleting, restoring).</summary>
    private readonly Lock gate = new();

    /// <summary>All snapshots, newest first.</summary>
    public List<SnapshotRow> Snapshots()
    {
        using var s = adminDb.Open();
        return s.Query("SELECT id, taken, note, length(filedata) AS size FROM snapshot ORDER BY taken DESC, id DESC", Map);
    }

    public SnapshotRow Snapshot(int id)
    {
        using var s = adminDb.Open();
        return s.Query("SELECT id, taken, note, length(filedata) AS size FROM snapshot WHERE id = $id", Map, ("$id", id))
            .SingleOrDefault() ?? throw new KeyNotFoundException($"No snapshot {id}.");
    }

    /// <summary>The snapshot's file.</summary>
    public byte[] File(int id)
    {
        using var s = adminDb.Open();
        return s.Query("SELECT filedata FROM snapshot WHERE id = $id", r => (byte[])r["filedata"], ("$id", id)).SingleOrDefault()
            ?? throw new KeyNotFoundException($"No snapshot {id}.");
    }

    /// <summary>Saves a snapshot of the live oncall.db. Returns its id.</summary>
    public int Take(string note)
    {
        note = RequireNote(note);
        lock (gate) return TakeUnlocked(note);
    }

    /// <summary>
    /// Saves an uploaded oncall.db as a snapshot, after checking that it is one this version of the app can restore.
    /// The upload is stored as a VACUUM INTO copy of itself: compact, and in the same form as a snapshot taken here.
    /// </summary>
    public int Add(string note, byte[] file)
    {
        note = RequireNote(note);
        if (file.Length == 0) throw new ArgumentException("The file is empty.");
        var uploaded = TempPath();
        var copy = TempPath();
        try
        {
            System.IO.File.WriteAllBytes(uploaded, file);
            Check(uploaded);
            VacuumInto(Db.ForFile(uploaded), copy);
            var data = System.IO.File.ReadAllBytes(copy);
            lock (gate) return Insert(note, data);
        }
        finally
        {
            Delete(uploaded);
            Delete(copy);
        }
    }

    /// <summary>Deletes a snapshot, then compacts admin.db so the space is given back.</summary>
    public void Delete(int id)
    {
        lock (gate)
        {
            using (var s = adminDb.Open())
                if (s.Execute("DELETE FROM snapshot WHERE id = $id", ("$id", id)) == 0)
                    throw new KeyNotFoundException($"No snapshot {id}.");
            try
            {
                using var s = adminDb.Open();
                s.Execute("VACUUM");
            }
            catch (SqliteException)
            {
                // Housekeeping only: the space is reused by later snapshots either way.
            }
        }
    }

    /// <summary>
    /// Replaces the live oncall.db with the snapshot. First checks the snapshot and saves the live database as a new
    /// snapshot ("Auto before restore of Id:nn"); afterwards brings the restored database up to date with any
    /// newer migrations. Returns the id of the automatic snapshot.
    /// </summary>
    public int Restore(int id)
    {
        lock (gate)
        {
            var source = TempPath();
            try
            {
                System.IO.File.WriteAllBytes(source, File(id));
                Check(source);
                var auto = TakeUnlocked($"Auto before restore of Id:{id}");
                PrepareForRestore(source);

                using (var from = new SqliteConnection(Db.ForFile(source).ConnectionString))
                using (var to = new SqliteConnection(oncallDb.ConnectionString))
                {
                    from.Open();
                    to.Open();
                    using (var busy = to.CreateCommand())
                    {
                        busy.CommandText = "PRAGMA busy_timeout = 10000;";
                        busy.ExecuteNonQuery();
                    }
                    from.BackupDatabase(to);
                    SqliteConnection.ClearPool(from);
                    SqliteConnection.ClearPool(to);
                }
                Migrator.Migrate(oncallDb);
                return auto;
            }
            finally
            {
                Delete(source);
            }
        }
    }

    /// <summary>
    /// Writes a consistent copy of a live database (oncall.db or admin.db) to a new temporary file and returns its
    /// path. The caller deletes it.
    /// </summary>
    public static string CopyOf(Db db)
    {
        var path = TempPath();
        VacuumInto(db, path);
        return path;
    }

    /// <summary>
    /// Checks that the file is an oncall.db this version can restore: a SQLite database that passes its integrity
    /// check, with the app's tables, at a schema version no newer than the code's.
    /// </summary>
    public static void Check(string path)
    {
        var db = new Db(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        DbSession s;
        try { s = db.Open(); }
        catch (SqliteException e) { throw new InvalidDataException("The file is not a SQLite database.", e); }
        using (s)
        {
            string integrity;
            try { integrity = s.Scalar<string>("PRAGMA integrity_check") ?? ""; }
            catch (SqliteException e) { throw new InvalidDataException("The file is not a SQLite database.", e); }
            if (integrity != "ok") throw new InvalidDataException($"The database is damaged: {integrity}");
            if (s.Scalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('provider', 'facility', 'schedule')") < 3)
                throw new InvalidDataException("The file is not an OnCall Scheduler database (oncall.db).");
            var version = Migrator.CurrentVersion(s);
            var latest = Migrator.LatestVersion();
            if (version > latest)
                throw new InvalidDataException(
                    $"The database is at schema version {version}, newer than this version of the app knows ({latest}).");
        }
    }

    private int TakeUnlocked(string note)
    {
        var path = CopyOf(oncallDb);
        try { return Insert(note, System.IO.File.ReadAllBytes(path)); }
        finally { Delete(path); }
    }

    private int Insert(string note, byte[] data)
    {
        using var s = adminDb.Open();
        return (int)s.Insert("INSERT INTO snapshot (taken, note, filedata) VALUES ($taken, $note, $data)",
            ("$taken", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture)),
            ("$note", note), ("$data", data));
    }

    /// <summary>
    /// Makes the snapshot file fit to be copied page for page into the live database:
    /// <list type="bullet">
    /// <item>The live database's Litestream bookkeeping tables (_litestream_*) replace the snapshot's own, so
    /// Litestream finds its state as it left it.</item>
    /// <item>The page size matches the live database's (the backup API can't change it in WAL mode).</item>
    /// </list>
    /// </summary>
    private void PrepareForRestore(string path)
    {
        int pageSize;
        List<(string Name, string Sql)> litestream;
        using (var live = oncallDb.Open())
        {
            pageSize = (int)live.Scalar<long>("PRAGMA page_size");
            litestream = live.Query("SELECT name, sql FROM sqlite_master WHERE type = 'table' AND name LIKE '\\_litestream%' ESCAPE '\\'",
                r => (r.Text("name"), r.Text("sql")));
        }

        using var s = Db.ForFile(path).Open();
        s.Execute("PRAGMA journal_mode = DELETE;");
        foreach (var name in s.Query("SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE '\\_litestream%' ESCAPE '\\'",
                     r => r.Text("name")))
            s.Execute($"DROP TABLE \"{name}\"");
        if (litestream.Count > 0)
        {
            s.Execute("ATTACH DATABASE $live AS live", ("$live", new SqliteConnectionStringBuilder(oncallDb.ConnectionString).DataSource));
            foreach (var (name, sql) in litestream)
            {
                s.Execute(sql);
                s.Execute($"INSERT INTO main.\"{name}\" SELECT * FROM live.\"{name}\"");
            }
            s.Execute("DETACH DATABASE live");
        }
        if (s.Scalar<long>("PRAGMA page_size") != pageSize)
        {
            s.Execute($"PRAGMA page_size = {pageSize};");
            s.Execute("VACUUM;");
        }
        SqliteConnection.ClearPool(s.Connection);
    }

    private static void VacuumInto(Db db, string path)
    {
        using (var s = db.Open())
        {
            s.Execute("VACUUM INTO $path", ("$path", path));
            SqliteConnection.ClearPool(s.Connection);
        }
    }

    private static string RequireNote(string? note)
    {
        var trimmed = note?.Trim() ?? "";
        if (trimmed.Length == 0) throw new ArgumentException("A note is required.");
        return trimmed;
    }

    private static string TempPath() => Path.Combine(Path.GetTempPath(), $"oncall-snapshot-{Guid.NewGuid():N}.db");

    private static void Delete(string path)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            if (System.IO.File.Exists(path + suffix)) System.IO.File.Delete(path + suffix);
    }

    private static SnapshotRow Map(SqliteDataReader r) => new(r.Int("id"), r.Text("taken"), r.Text("note"), r.GetInt64(r.GetOrdinal("size")));
}
