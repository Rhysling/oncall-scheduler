using System.Security.Claims;
using OnCall.Api.Auth;
using OnCall.Data;

namespace OnCall.Api.Endpoints;

/// <param name="Password">The new user's first password.</param>
public sealed record NewUserInput(string Username, string Name, string? Email, string? CellPhone, UserRole Role, string Password,
    bool Active = true);

public sealed record SetPasswordInput(string Password);

/// <summary>Users and their roles. Administrators only, like the rest of /api.</summary>
public static class UserEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/users").WithTags("Users");
        group.MapGet("/", (UserStore s) => TypedResults.Ok(s.Users())).WithName("ListUsers");
        group.MapPost("/", (NewUserInput input, UserStore s) =>
        {
            UserStore.RequirePassword(input.Password);
            var id = s.Add(new UserInput(input.Username, input.Name, input.Email, input.CellPhone, input.Role, input.Active),
                PasswordHash.Create(input.Password));
            return TypedResults.Created($"/api/users/{id}", s.User(id));
        }).WithName("AddUser");
        group.MapPut("/{id:int}", (int id, UserInput input, UserStore s) =>
        {
            s.Update(id, input);
            return TypedResults.Ok(s.User(id));
        }).WithName("UpdateUser");
        // Ends the user's sessions (except this one, when administrators set their own).
        group.MapPut("/{id:int}/password", async (int id, SetPasswordInput input, UserStore s, ClaimsPrincipal principal, HttpContext http) =>
        {
            UserStore.RequirePassword(input.Password);
            s.SetPasswordHash(id, PasswordHash.Create(input.Password));
            if (Session.UserId(principal) == id) await Session.SignIn(http, s.CredentialsById(id)!);
            return TypedResults.NoContent();
        }).WithName("SetUserPassword");
    }
}
