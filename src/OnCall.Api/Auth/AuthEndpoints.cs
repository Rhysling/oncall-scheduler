using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;

namespace OnCall.Api.Auth;

/// <summary>The single administrator account, from configuration section "Auth".</summary>
public sealed class AdminAccount
{
    public string Username { get; init; } = "admin";
    /// <summary>A <see cref="PasswordHash"/> string. Generate one with: dotnet run --project src/OnCall.Api -- hash-password</summary>
    public string PasswordHash { get; init; } = "";
}

public sealed record LoginRequest(string Username, string Password);

public sealed record CurrentUser(string Username);

public static class AuthEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/login", Login).WithName("Login").AllowAnonymous();
        // Cast: a (HttpContext) => Task handler would otherwise bind as a raw RequestDelegate (result ignored, not in OpenAPI).
        group.MapPost("/logout", (Delegate)Logout).WithName("Logout");
        group.MapGet("/me", Me).WithName("CurrentUser");
    }

    private static async Task<Results<Ok<CurrentUser>, UnauthorizedHttpResult>> Login(
        LoginRequest request, AdminAccount account, HttpContext http)
    {
        var userOk = string.Equals(request.Username, account.Username, StringComparison.OrdinalIgnoreCase);
        // Verify even when the user name is wrong, so timing doesn't reveal which part failed.
        var passwordOk = PasswordHash.Verify(request.Password ?? "", account.PasswordHash);
        if (!userOk || !passwordOk) return TypedResults.Unauthorized();

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, account.Username)], CookieAuthenticationDefaults.AuthenticationScheme);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return TypedResults.Ok(new CurrentUser(account.Username));
    }

    private static async Task<NoContent> Logout(HttpContext http)
    {
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return TypedResults.NoContent();
    }

    private static Ok<CurrentUser> Me(ClaimsPrincipal user) => TypedResults.Ok(new CurrentUser(user.Identity?.Name ?? ""));
}
