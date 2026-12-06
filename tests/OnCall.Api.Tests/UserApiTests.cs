using System.Net;
using OnCall.Api.Auth;
using OnCall.Api.Endpoints;
using OnCall.Data;

namespace OnCall.Api.Tests;

public class UserApiTests
{
    private static NewUserInput Provider(string username = "pat") =>
        new(username, "Pat Provider", "pat@example.com", "406-555-0101", UserRole.Provider, "provider-pass");

    [Fact]
    public async Task The_development_admin_is_the_first_user()
    {
        using var factory = new ApiFactory();
        var admin = await factory.LoggedInClient();
        var me = await (await admin.GetAsync("/api/auth/me")).Read<CurrentUser>();
        Assert.Equal(("admin", UserRole.Admin), (me.Username, me.Role));
        var users = await (await admin.GetAsync("/api/users")).Read<List<UserRow>>();
        Assert.Equal("Administrator", Assert.Single(users).Name);
    }

    [Fact]
    public async Task A_provider_can_sign_in_but_has_no_permissions()
    {
        using var factory = new ApiFactory();
        var admin = await factory.LoggedInClient();
        var created = await (await admin.Post("/api/users", Provider())).Read<UserRow>();
        Assert.Equal(("pat", "4065550101", UserRole.Provider), (created.Username, created.CellPhone, created.Role));

        var pat = await factory.LoggedInClient("pat", "provider-pass");
        Assert.Equal(UserRole.Provider, (await (await pat.GetAsync("/api/auth/me")).Read<CurrentUser>()).Role);
        Assert.Equal(HttpStatusCode.Forbidden, (await pat.GetAsync("/api/providers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await pat.GetAsync("/api/users")).StatusCode);

        // A role change applies to the open session.
        (await admin.Put($"/api/users/{created.Id}", new UserInput("pat", "Pat", null, null, UserRole.Admin))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await pat.GetAsync("/api/providers")).StatusCode);
    }

    [Fact]
    public async Task Deactivating_a_user_ends_their_session_and_blocks_sign_in()
    {
        using var factory = new ApiFactory();
        var admin = await factory.LoggedInClient();
        var id = (await (await admin.Post("/api/users", Provider())).Read<UserRow>()).Id;
        var pat = await factory.LoggedInClient("pat", "provider-pass");

        (await admin.Put($"/api/users/{id}", new UserInput("pat", "Pat", null, null, UserRole.Provider, Active: false)))
            .EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await pat.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await factory.CreateClient().Post("/api/auth/login", new LoginRequest("pat", "provider-pass"))).StatusCode);
    }

    [Fact]
    public async Task An_admin_setting_a_password_ends_the_users_sessions()
    {
        using var factory = new ApiFactory();
        var admin = await factory.LoggedInClient();
        var id = (await (await admin.Post("/api/users", Provider())).Read<UserRow>()).Id;
        var pat = await factory.LoggedInClient("pat", "provider-pass");

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Put($"/api/users/{id}/password", new SetPasswordInput("short"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Put($"/api/users/{id}/password", new SetPasswordInput("a new password"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await pat.GetAsync("/api/auth/me")).StatusCode);
        await factory.LoggedInClient("pat", "a new password");

        // Setting your own password here keeps your session.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Put("/api/users/1/password", new SetPasswordInput("admin password"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/users")).StatusCode);
    }

    [Fact]
    public async Task Any_user_can_change_their_own_password_giving_the_current_one()
    {
        using var factory = new ApiFactory();
        var admin = await factory.LoggedInClient();
        await admin.Post("/api/users", Provider());
        var pat = await factory.LoggedInClient("pat", "provider-pass");
        var patElsewhere = await factory.LoggedInClient("pat", "provider-pass");

        Assert.Equal(HttpStatusCode.BadRequest,
            (await pat.Put("/api/auth/password", new ChangeOwnPasswordRequest("wrong", "brand new pass"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await pat.Put("/api/auth/password", new ChangeOwnPasswordRequest("provider-pass", "brand new pass"))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await pat.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await patElsewhere.GetAsync("/api/auth/me")).StatusCode);
        await factory.LoggedInClient("pat", "brand new pass");
    }

    [Fact]
    public async Task Duplicates_and_removing_the_last_admin_are_refused()
    {
        using var factory = new ApiFactory();
        var admin = await factory.LoggedInClient();
        await admin.Post("/api/users", Provider());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post("/api/users", Provider("PAT"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post("/api/users", Provider("pat2"))).StatusCode); // same email
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.Put("/api/users/1", new UserInput("admin", "Administrator", null, null, UserRole.Provider))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.Put("/api/users/99", new UserInput("x", "X", null, null, UserRole.Provider))).StatusCode);
    }
}
