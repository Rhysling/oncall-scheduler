using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using OnCall.Api;
using OnCall.Api.Auth;
using OnCall.Api.Endpoints;
using OnCall.Data;

// Utility: print a password hash for the Auth:PasswordHash setting, then exit.
//   dotnet run --project src/OnCall.Api -- hash-password            (prompts on stdin)
if (args is ["hash-password", ..])
{
    var password = args.Length > 1 ? args[1] : Console.ReadLine() ?? "";
    Console.WriteLine(PasswordHash.Create(password));
    return;
}

var builder = WebApplication.CreateBuilder(args);

// Database: Database:Path, relative to the content root unless absolute (on Fly.io: /data/oncall.db).
var dbPath = Path.GetFullPath(builder.Configuration["Database:Path"] ?? "data/oncall.db", builder.Environment.ContentRootPath);
Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
var db = Db.ForFile(dbPath);
builder.Services.AddSingleton(db);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ReferenceStore>();
builder.Services.AddSingleton<PreferenceStore>();
builder.Services.AddSingleton<RuleStore>();
builder.Services.AddSingleton<SettingsStore>();
builder.Services.AddSingleton<ScheduleStore>();
builder.Services.AddSingleton<CoverageStore>();
builder.Services.AddSingleton<SolverRunStore>();
builder.Services.AddSingleton<ProblemLoader>();
builder.Services.AddSingleton<ScheduleService>();

// The single administrator. Production refuses to start without a password hash.
var account = builder.Configuration.GetSection("Auth").Get<AdminAccount>() ?? new AdminAccount();
if (string.IsNullOrWhiteSpace(account.PasswordHash))
{
    if (!builder.Environment.IsDevelopment())
        throw new InvalidOperationException("Auth:PasswordHash is not set. Generate one with: dotnet run --project src/OnCall.Api -- hash-password");
    account = new AdminAccount { Username = account.Username, PasswordHash = PasswordHash.Create("admin") };
    Console.WriteLine("WARNING: Auth:PasswordHash is not set; using the development login admin / admin.");
}
builder.Services.AddSingleton(account);

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "oncall_auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
        // An API: answer 401/403 instead of redirecting to a login page.
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
    });
builder.Services.AddAuthorization();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict; // numbers are numbers (also in the OpenAPI schema)
});
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi();

var app = builder.Build();

Migrator.Migrate(db);

app.UseExceptionHandler();
app.UseDefaultFiles();
app.UseStaticFiles(); // the SvelteKit build, copied to wwwroot
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment()) app.MapOpenApi(); // /openapi/v1.json, used to generate the TypeScript client

AuthEndpoints.Map(app.MapGroup("/api/auth").RequireAuthorization());
var api = app.MapGroup("/api").RequireAuthorization();
ReferenceEndpoints.Map(api);
PreferenceEndpoints.Map(api);
RuleEndpoints.Map(api);
SettingsEndpoints.Map(api);
CoverageEndpoints.Map(api);
ScheduleEndpoints.Map(api);

// Unknown /api routes are 404s; everything else falls through to the single-page app.
app.MapFallback("/api/{**rest}", () => Results.NotFound()).AllowAnonymous();
app.MapFallbackToFile("index.html").AllowAnonymous();

app.Run();

/// <summary>Exposed for WebApplicationFactory in tests.</summary>
public partial class Program;
