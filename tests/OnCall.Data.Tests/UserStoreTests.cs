namespace OnCall.Data.Tests;

public class UserStoreTests
{
    private static UserInput Admin(string username = "ann") => new(username, "Ann Admin", null, null, UserRole.Admin);

    [Fact]
    public void Adds_and_updates_a_user_normalizing_email_and_phone()
    {
        using var t = new TestDb();
        var id = t.Users.Add(new UserInput(" bob ", " Bob Provider ", " bob@example.com ", "(406) 555-0101", UserRole.Provider), "hash");

        var bob = t.Users.User(id);
        Assert.Equal(("bob", "Bob Provider", "bob@example.com", "4065550101", UserRole.Provider, true),
            (bob.Username, bob.Name, bob.Email, bob.CellPhone, bob.Role, bob.Active));
        Assert.Equal("hash", t.Users.CredentialsByUsername("BOB")!.PasswordHash); // user names ignore case

        t.Users.Add(Admin(), "hash");
        t.Users.Update(id, new UserInput("bob", "Bob", null, "+1 406 555 0101", UserRole.Admin, Active: false));
        bob = t.Users.User(id);
        Assert.Equal((null, "+14065550101", UserRole.Admin, false), (bob.Email, bob.CellPhone, bob.Role, bob.Active));
    }

    [Theory]
    [InlineData("", "Name", null, null)]
    [InlineData("two words", "Name", null, null)]
    [InlineData("x", " ", null, null)]
    [InlineData("x", "Name", "not-an-email", null)]
    [InlineData("x", "Name", "a@localhost", null)]
    [InlineData("x", "Name", null, "555-12")]
    [InlineData("x", "Name", null, "call me")]
    [InlineData("x", "Name", null, "406+5550101")]
    public void Rejects_invalid_fields(string username, string name, string? email, string? phone)
    {
        using var t = new TestDb();
        Assert.Throws<ArgumentException>(() => t.Users.Add(new UserInput(username, name, email, phone, UserRole.Provider), "hash"));
    }

    [Fact]
    public void User_name_email_and_phone_are_unique_ignoring_case_and_format()
    {
        using var t = new TestDb();
        t.Users.Add(new UserInput("ann", "Ann", "Ann@Example.com", "406-555-0101", UserRole.Admin), "hash");
        var other = t.Users.Add(new UserInput("bob", "Bob", null, null, UserRole.Provider), "hash");

        Assert.Throws<DuplicateValueException>(() => t.Users.Add(new UserInput("ANN", "Other", null, null, UserRole.Provider), "hash"));
        Assert.Throws<DuplicateValueException>(() => t.Users.Update(other, new UserInput("bob", "Bob", "ann@example.com", null, UserRole.Provider)));
        Assert.Throws<DuplicateValueException>(() => t.Users.Update(other, new UserInput("bob", "Bob", null, "(406) 555 0101", UserRole.Provider)));
    }

    [Fact]
    public void Keeps_at_least_one_active_administrator()
    {
        using var t = new TestDb();
        var ann = t.Users.Add(Admin(), "hash");
        Assert.Throws<InvalidOperationException>(() => t.Users.Update(ann, Admin() with { Role = UserRole.Provider }));
        Assert.Throws<InvalidOperationException>(() => t.Users.Update(ann, Admin() with { Active = false }));
        Assert.Equal(UserRole.Admin, t.Users.User(ann).Role); // rolled back

        t.Users.Add(Admin("zoe"), "hash");
        t.Users.Update(ann, Admin() with { Role = UserRole.Provider });
        Assert.Equal(UserRole.Provider, t.Users.User(ann).Role);
    }

    [Fact]
    public void Setting_a_password_changes_the_security_stamp()
    {
        using var t = new TestDb();
        var id = t.Users.Add(Admin(), "old");
        var before = t.Users.CredentialsById(id)!;
        t.Users.SetPasswordHash(id, "new");
        var after = t.Users.CredentialsById(id)!;
        Assert.Equal("new", after.PasswordHash);
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
        Assert.Throws<KeyNotFoundException>(() => t.Users.SetPasswordHash(999, "x"));
    }

    [Fact]
    public void Requires_passwords_of_eight_characters()
    {
        Assert.Throws<ArgumentException>(() => UserStore.RequirePassword("short"));
        Assert.Throws<ArgumentException>(() => UserStore.RequirePassword(null));
        UserStore.RequirePassword("long enough");
    }

    [Fact]
    public void Users_from_an_older_oncall_db_are_copied_to_admin_db_once_and_migration_0010_drops_them()
    {
        using var t = new TestDb(migrate: false);
        Migrator.Migrate(t.AdminDb, MigrationSet.Admin);
        using (var s = t.Db.Open())
        {
            s.Execute("CREATE TABLE schema_version (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)");
            foreach (var m in Migrator.All().Where(m => m.Version <= 9))
            {
                s.Execute(m.Sql);
                s.Execute("INSERT INTO schema_version VALUES ($v, $n, '2026-12-01T00:00:00Z')", ("$v", m.Version), ("$n", m.Name));
            }
            s.Execute("""
                INSERT INTO app_user (id, username, name, email, role, active, password_hash, security_stamp, created_at)
                VALUES (3, 'ann', 'Ann', 'ann@example.com', 'Admin', 1, 'hash-a', 'stamp-a', '2026-12-01T00:00:00.000Z'),
                       (7, 'bob', 'Bob', NULL, 'Provider', 0, 'hash-b', 'stamp-b', '2026-12-02T00:00:00.000Z')
                """);
        }

        Assert.Equal(2, t.Users.CopyUsersFrom(t.Db));
        Assert.Equal(0, t.Users.CopyUsersFrom(t.Db)); // only into an admin.db without users

        var ann = t.Users.CredentialsById(3)!;
        Assert.Equal(("ann", "hash-a", "stamp-a", true), (ann.Username, ann.PasswordHash, ann.SecurityStamp, ann.Active));
        var bob = t.Users.User(7);
        Assert.Equal((UserRole.Provider, false, "2026-12-02T00:00:00.000Z"), (bob.Role, bob.Active, bob.CreatedAt));

        Assert.Equal(10, Migrator.Migrate(t.Db).First()); // and any later migrations
        using var check = t.Db.Open();
        Assert.Equal(0, check.Scalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE name = 'app_user'"));
        Assert.Equal(0, t.Users.CopyUsersFrom(t.Db));
    }

    [Fact]
    public void Nothing_to_copy_from_a_new_oncall_db()
    {
        using var t = new TestDb();
        Assert.Equal(0, t.Users.CopyUsersFrom(t.Db));
        Assert.False(t.Users.Any());
    }
}
