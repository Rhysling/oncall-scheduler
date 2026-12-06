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
}
