using System.Net.Mail;
using System.Security.Cryptography;

namespace OnCall.Data;

/// <summary>What a user may do. An Admin may do everything; a Provider has no permissions yet.</summary>
public enum UserRole { Admin, Provider }

/// <summary>A user as shown and edited. The password hash and security stamp stay inside the store and sign-in.</summary>
public sealed record UserRow(int Id, string Username, string Name, string? Email, string? CellPhone, UserRole Role, bool Active,
    string CreatedAt, string UpdatedAt);

/// <summary>The fields an administrator edits.</summary>
public sealed record UserInput(string Username, string Name, string? Email, string? CellPhone, UserRole Role, bool Active = true);

/// <summary>What sign-in and session checks need about a user.</summary>
public sealed record UserCredentials(int Id, string Username, UserRole Role, bool Active, string PasswordHash, string SecurityStamp);

/// <summary>Users: who signs in, and with which role.</summary>
public sealed class UserStore(Db db)
{
    public const int MinPasswordLength = 8;

    public List<UserRow> Users()
    {
        using var s = db.Open();
        return s.Query($"SELECT {Columns} FROM app_user ORDER BY name", Map);
    }

    public UserRow User(int id)
    {
        using var s = db.Open();
        return s.Query($"SELECT {Columns} FROM app_user WHERE id = $id", Map, ("$id", id)).SingleOrDefault()
            ?? throw new KeyNotFoundException($"No user {id}.");
    }

    public bool Any()
    {
        using var s = db.Open();
        return s.Scalar<long>("SELECT COUNT(*) FROM app_user") > 0;
    }

    /// <summary>
    /// Copies the users of an oncall.db from before migration 0010 (which drops its app_user) into this store's
    /// admin.db, keeping ids, password hashes and security stamps, so sessions carry on. Does nothing once this
    /// store has users, or when the other database has no app_user. Returns the number copied.
    /// </summary>
    public int CopyUsersFrom(Db oncallDb)
    {
        if (Any()) return 0;
        using var from = oncallDb.Open();
        if (from.Scalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'app_user'") == 0) return 0;
        const string all = Columns + ", password_hash, security_stamp";
        var rows = from.Query($"SELECT {all} FROM app_user", r => Enumerable.Range(0, r.FieldCount).Select(r.GetValue).ToArray());
        if (rows.Count == 0) return 0;

        using var s = db.Open();
        s.Begin();
        var names = all.Split(", ");
        var sql = $"INSERT INTO app_user ({all}) VALUES ({string.Join(", ", names.Select(n => "$" + n))})";
        foreach (var row in rows)
            s.Execute(sql, names.Select((n, i) => ("$" + n, (object?)row[i])).ToArray());
        s.Commit();
        return rows.Count;
    }

    /// <summary>Adds a user with a password hash (the caller hashes; see <see cref="RequirePassword"/>).</summary>
    public int Add(UserInput input, string passwordHash)
    {
        var u = Normalize(input);
        using var s = db.Open();
        s.Begin();
        RequireUnique(s, null, u);
        var id = (int)s.Insert("""
            INSERT INTO app_user (username, name, email, cell_phone, role, active, password_hash, security_stamp)
            VALUES ($username, $name, $email, $phone, $role, $active, $hash, $stamp)
            """,
            ("$username", u.Username), ("$name", u.Name), ("$email", u.Email), ("$phone", u.CellPhone), ("$role", u.Role),
            ("$active", u.Active), ("$hash", passwordHash), ("$stamp", NewStamp()));
        s.Commit();
        return id;
    }

    /// <summary>Updates a user's details. Refuses to leave no active administrator.</summary>
    public void Update(int id, UserInput input)
    {
        var u = Normalize(input);
        using var s = db.Open();
        s.Begin();
        RequireUnique(s, id, u);
        RequireOne(s.Execute("""
            UPDATE app_user SET username = $username, name = $name, email = $email, cell_phone = $phone, role = $role,
                active = $active, updated_at = $now
            WHERE id = $id
            """,
            ("$id", id), ("$username", u.Username), ("$name", u.Name), ("$email", u.Email), ("$phone", u.CellPhone),
            ("$role", u.Role), ("$active", u.Active), ("$now", Dates.Now())), id);
        if (s.Scalar<long>("SELECT COUNT(*) FROM app_user WHERE role = 'Admin' AND active = 1") == 0)
            throw new InvalidOperationException("There must be at least one active administrator.");
        s.Commit();
    }

    /// <summary>Replaces the password hash and the security stamp, which ends the user's other sessions.</summary>
    public void SetPasswordHash(int id, string passwordHash)
    {
        using var s = db.Open();
        RequireOne(s.Execute("UPDATE app_user SET password_hash = $hash, security_stamp = $stamp, updated_at = $now WHERE id = $id",
            ("$id", id), ("$hash", passwordHash), ("$stamp", NewStamp()), ("$now", Dates.Now())), id);
    }

    public UserCredentials? CredentialsByUsername(string username)
    {
        using var s = db.Open();
        return s.Query($"SELECT {CredentialColumns} FROM app_user WHERE username = $u", MapCredentials, ("$u", username.Trim()))
            .SingleOrDefault();
    }

    public UserCredentials? CredentialsById(int id)
    {
        using var s = db.Open();
        return s.Query($"SELECT {CredentialColumns} FROM app_user WHERE id = $id", MapCredentials, ("$id", id)).SingleOrDefault();
    }

    /// <summary>Rejects a password too short to be set. Existing hashes (such as the bootstrap one) aren't checked.</summary>
    public static void RequirePassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
            throw new ArgumentException($"The password must be at least {MinPasswordLength} characters.");
    }

    /// <summary>Digits, with a leading + if it was entered with one; null when blank. 7 to 15 digits.</summary>
    public static string? NormalizePhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return null;
        var trimmed = phone.Trim();
        if (trimmed.Any(c => !(char.IsAsciiDigit(c) || c is '+' or ' ' or '-' or '.' or '(' or ')')) || trimmed.LastIndexOf('+') > 0)
            throw new ArgumentException($"\"{trimmed}\" is not a phone number.");
        var digits = new string(trimmed.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length is < 7 or > 15) throw new ArgumentException($"\"{trimmed}\" is not a phone number: it needs 7 to 15 digits.");
        return trimmed.StartsWith('+') ? "+" + digits : digits;
    }

    public static string? NormalizeEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var trimmed = email.Trim();
        if (!MailAddress.TryCreate(trimmed, out var address) || address.Address != trimmed || !address.Host.Contains('.'))
            throw new ArgumentException($"\"{trimmed}\" is not an email address.");
        return trimmed;
    }

    private static UserInput Normalize(UserInput u)
    {
        var username = u.Username?.Trim() ?? "";
        if (username.Length == 0) throw new ArgumentException("User name is required.");
        if (username.Any(char.IsWhiteSpace)) throw new ArgumentException("A user name cannot contain spaces.");
        if (string.IsNullOrWhiteSpace(u.Name)) throw new ArgumentException("Name is required.");
        if (!Enum.IsDefined(u.Role)) throw new ArgumentException($"Unknown role {u.Role}.");
        return u with { Username = username, Name = u.Name.Trim(), Email = NormalizeEmail(u.Email), CellPhone = NormalizePhone(u.CellPhone) };
    }

    /// <summary>User name, email and cell phone each belong to one user (ignoring case).</summary>
    private static void RequireUnique(DbSession s, int? id, UserInput u)
    {
        var other = s.Query("""
            SELECT name, username, email, cell_phone FROM app_user
            WHERE (username = $username OR email = $email OR cell_phone = $phone) AND id IS NOT $id
            """,
            r => (Name: r.Text("name"), Username: r.Text("username"), Email: r.TextOrNull("email"), Phone: r.TextOrNull("cell_phone")),
            ("$username", u.Username), ("$email", u.Email), ("$phone", u.CellPhone), ("$id", id)).FirstOrDefault();
        if (other.Name is null) return;
        var what = string.Equals(other.Username, u.Username, StringComparison.OrdinalIgnoreCase) ? $"the user name \"{other.Username}\""
            : string.Equals(other.Email, u.Email, StringComparison.OrdinalIgnoreCase) ? $"the email {other.Email}"
            : $"the cell phone {other.Phone}";
        throw new DuplicateValueException($"Another user ({other.Name}) already has {what}.");
    }

    private static void RequireOne(int rows, int id)
    {
        if (rows == 0) throw new KeyNotFoundException($"No user {id}.");
    }

    private static string NewStamp() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    private const string Columns = "id, username, name, email, cell_phone, role, active, created_at, updated_at";
    private const string CredentialColumns = "id, username, role, active, password_hash, security_stamp";

    private static UserRow Map(Microsoft.Data.Sqlite.SqliteDataReader r) => new(r.Int("id"), r.Text("username"), r.Text("name"),
        r.TextOrNull("email"), r.TextOrNull("cell_phone"), Enum.Parse<UserRole>(r.Text("role")), r.Bool("active"),
        r.Text("created_at"), r.Text("updated_at"));

    private static UserCredentials MapCredentials(Microsoft.Data.Sqlite.SqliteDataReader r) => new(r.Int("id"), r.Text("username"),
        Enum.Parse<UserRole>(r.Text("role")), r.Bool("active"), r.Text("password_hash"), r.Text("security_stamp"));
}
