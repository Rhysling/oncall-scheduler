using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using OnCall.Data;

namespace OnCall.Api.Auth;

/// <summary>
/// The first administrator, from configuration section "Auth". Used only to create the first user when there are
/// none; after that, users are managed in the app and this setting is ignored.
/// </summary>
public sealed class BootstrapAdmin
{
    public string Username { get; init; } = "admin";
    /// <summary>A <see cref="PasswordHash"/> string. Generate one with: dotnet run --project src/OnCall.Api -- hash-password</summary>
    public string PasswordHash { get; init; } = "";
}

public sealed record LoginRequest(string Username, string Password);

public sealed record CurrentUser(int Id, string Username, string Name, UserRole Role);

public sealed record ChangeOwnPasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>Sign-in sessions: a cookie naming the user, their role, and the security stamp it was issued with.</summary>
public static class Session
{
    public const string AdminPolicy = "Admin";
    private const string StampClaim = "oncall:stamp";

    /// <summary>Signs the user in (or renews the current session after a password change).</summary>
    public static Task SignIn(HttpContext http, UserCredentials user) =>
        http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Principal(user));

    public static int? UserId(ClaimsPrincipal principal) =>
        int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static ClaimsPrincipal Principal(UserCredentials user) => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        new Claim(ClaimTypes.Name, user.Username),
        new Claim(ClaimTypes.Role, user.Role.ToString()),
        new Claim(StampClaim, user.SecurityStamp),
    ], CookieAuthenticationDefaults.AuthenticationScheme));

    /// <summary>
    /// Checks each request's session against the database, so deactivating a user or changing their password ends
    /// their sessions at once, and a change of role or user name applies at once.
    /// </summary>
    public static async Task Validate(CookieValidatePrincipalContext ctx)
    {
        var principal = ctx.Principal!;
        var user = UserId(principal) is { } id ? ctx.HttpContext.RequestServices.GetRequiredService<UserStore>().CredentialsById(id) : null;
        if (user is null || !user.Active || user.SecurityStamp != principal.FindFirstValue(StampClaim))
        {
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }
        if (user.Username != principal.Identity?.Name || !principal.IsInRole(user.Role.ToString()))
        {
            ctx.ReplacePrincipal(Principal(user));
            ctx.ShouldRenew = true;
        }
    }
}

public static class AuthEndpoints
{
    /// <summary>Verified when the user name is unknown, so timing doesn't reveal which part of a sign-in failed.</summary>
    private static readonly string DummyHash = PasswordHash.Create(Guid.NewGuid().ToString());

    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/login", Login).WithName("Login").AllowAnonymous();
        // Cast: a (HttpContext) => Task handler would otherwise bind as a raw RequestDelegate (result ignored, not in OpenAPI).
        group.MapPost("/logout", (Delegate)Logout).WithName("Logout");
        group.MapGet("/me", Me).WithName("CurrentUser");
        group.MapPut("/password", ChangeOwnPassword).WithName("ChangeOwnPassword");
    }

    private static async Task<Results<Ok<CurrentUser>, UnauthorizedHttpResult>> Login(LoginRequest request, UserStore users, HttpContext http)
    {
        var user = users.CredentialsByUsername(request.Username ?? "");
        var passwordOk = PasswordHash.Verify(request.Password ?? "", user?.PasswordHash ?? DummyHash);
        if (user is null || !user.Active || !passwordOk) return TypedResults.Unauthorized();

        await Session.SignIn(http, user);
        return TypedResults.Ok(ToCurrent(users.User(user.Id)));
    }

    private static async Task<NoContent> Logout(HttpContext http)
    {
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return TypedResults.NoContent();
    }

    private static Ok<CurrentUser> Me(ClaimsPrincipal principal, UserStore users) =>
        TypedResults.Ok(ToCurrent(users.User(Session.UserId(principal)!.Value)));

    /// <summary>Any signed-in user may change their own password, giving the current one. Their other sessions end.</summary>
    private static async Task<NoContent> ChangeOwnPassword(ChangeOwnPasswordRequest request, ClaimsPrincipal principal, UserStore users,
        HttpContext http)
    {
        var id = Session.UserId(principal)!.Value;
        if (!PasswordHash.Verify(request.CurrentPassword ?? "", users.CredentialsById(id)!.PasswordHash))
            throw new ArgumentException("The current password is wrong.");
        UserStore.RequirePassword(request.NewPassword);
        users.SetPasswordHash(id, PasswordHash.Create(request.NewPassword));
        await Session.SignIn(http, users.CredentialsById(id)!); // keep this session, with the new stamp
        return TypedResults.NoContent();
    }

    private static CurrentUser ToCurrent(UserRow u) => new(u.Id, u.Username, u.Name, u.Role);
}
