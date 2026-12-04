using System.Globalization;
using Microsoft.Data.Sqlite;

namespace OnCall.Data;

/// <summary>Opens connections to the SQLite database. One instance per database file.</summary>
public sealed class Db(string connectionString)
{
    public string ConnectionString { get; } = connectionString;

    public static Db ForFile(string path) => new(new SqliteConnectionStringBuilder
    {
        DataSource = path,
        ForeignKeys = true,
        Pooling = true,
    }.ToString());

    /// <summary>Opens a session (connection, optionally with a transaction). Dispose it when done.</summary>
    public DbSession Open()
    {
        var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        var session = new DbSession(connection);
        session.Execute("PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;");
        return session;
    }
}

/// <summary>
/// A connection plus an optional transaction, with small raw-SQL helpers. Parameters are passed as
/// (name, value) pairs; <see cref="DateOnly"/>, bool and enums are converted to their stored forms.
/// </summary>
public sealed class DbSession(SqliteConnection connection) : IDisposable
{
    public SqliteConnection Connection { get; } = connection;
    public SqliteTransaction? Transaction { get; private set; }

    public void Begin() => Transaction = Connection.BeginTransaction();

    public void Commit()
    {
        Transaction?.Commit();
        Transaction?.Dispose();
        Transaction = null;
    }

    public int Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = Command(sql, parameters);
        return cmd.ExecuteNonQuery();
    }

    public T? Scalar<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = Command(sql, parameters);
        var value = cmd.ExecuteScalar();
        if (value is null or DBNull) return default;
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using var cmd = Command(sql, parameters);
        using var reader = cmd.ExecuteReader();
        var list = new List<T>();
        while (reader.Read()) list.Add(map(reader));
        return list;
    }

    /// <summary>INSERT … and return the new row id.</summary>
    public long Insert(string sql, params (string Name, object? Value)[] parameters)
    {
        Execute(sql, parameters);
        return Scalar<long>("SELECT last_insert_rowid()");
    }

    public SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
    {
        var cmd = Connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = Transaction;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, ToDb(value));
        return cmd;
    }

    public void Dispose()
    {
        Transaction?.Dispose(); // rolls back if not committed
        Connection.Dispose();
    }

    public static object ToDb(object? value) => value switch
    {
        null => DBNull.Value,
        DateOnly d => Dates.Format(d),
        bool b => b ? 1 : 0,
        Enum e => e.ToString(),
        _ => value,
    };
}

public static class Dates
{
    public static string Format(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static DateOnly Parse(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string Now() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}

/// <summary>Typed reads that handle NULLs and stored date text.</summary>
public static class ReaderExtensions
{
    public static DateOnly Date(this SqliteDataReader r, string column) => Dates.Parse(r.GetString(r.GetOrdinal(column)));

    public static DateOnly? DateOrNull(this SqliteDataReader r, string column)
    {
        var i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : Dates.Parse(r.GetString(i));
    }

    public static int Int(this SqliteDataReader r, string column) => r.GetInt32(r.GetOrdinal(column));

    public static int? IntOrNull(this SqliteDataReader r, string column)
    {
        var i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : r.GetInt32(i);
    }

    public static long? LongOrNull(this SqliteDataReader r, string column)
    {
        var i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : r.GetInt64(i);
    }

    public static string Text(this SqliteDataReader r, string column) => r.GetString(r.GetOrdinal(column));

    public static string? TextOrNull(this SqliteDataReader r, string column)
    {
        var i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    public static bool Bool(this SqliteDataReader r, string column) => r.GetInt32(r.GetOrdinal(column)) != 0;
}
