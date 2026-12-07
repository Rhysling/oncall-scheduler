using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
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
// admin.db: users and the snapshots of oncall.db, kept apart so restoring a snapshot never touches them.
// Database:AdminPath, relative to the content root unless absolute; by default admin.db beside oncall.db.
var adminPath = builder.Configuration["Database:AdminPath"] is { Length: > 0 } configuredAdminPath
    ? Path.GetFullPath(configuredAdminPath, builder.Environment.ContentRootPath)
    : Path.Combine(Path.GetDirectoryName(dbPath)!, "admin.db");
Directory.CreateDirectory(Path.GetDirectoryName(adminPath)!);
var adminDb = new AdminDb(Db.ForFile(adminPath));
builder.Services.AddSingleton(adminDb);
builder.Services.AddSingleton(new SnapshotStore(db, adminDb.Db));
builder.Services.AddSingleton<DbGate>();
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

builder.Services.AddSingleton(new UserStore(adminDb.Db));
// Creates the first administrator when there are no users yet (below, after migrating).
var bootstrap = builder.Configuration.GetSection("Auth").Get<BootstrapAdmin>() ?? new BootstrapAdmin();

// Keys that sign the auth cookie. On Fly.io they live on the volume (DataProtection:KeysPath = /data/keys),
// so a redeploy doesn't sign everyone out. Locally the default per-user key store is fine.
if (builder.Configuration["DataProtection:KeysPath"] is { Length: > 0 } keysPath)
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keysPath));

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
        o.Events.OnValidatePrincipal = Session.Validate;
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Session.AdminPolicy, p => p.RequireRole(nameof(UserRole.Admin)));

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict; // numbers are numbers (also in the OpenAPI schema)
});
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi();

var app = builder.Build();

PrepareDatabases(app, db, adminDb.Db);
SeedFirstAdmin(app.Services.GetRequiredService<UserStore>(), bootstrap, app.Environment);

app.UseExceptionHandler();
app.UseDefaultFiles();
app.UseStaticFiles(); // the SvelteKit build, copied to wwwroot
app.UseAuthentication();
app.UseAuthorization();
app.Use(DbGate.Middleware); // holds requests back while a snapshot is restored

if (app.Environment.IsDevelopment()) app.MapOpenApi(); // /openapi/v1.json, used to generate the TypeScript client

AuthEndpoints.Map(app.MapGroup("/api/auth").RequireAuthorization());
var api = app.MapGroup("/api").RequireAuthorization(Session.AdminPolicy); // Admins may do everything; Providers nothing yet
ReferenceEndpoints.Map(api);
PreferenceEndpoints.Map(api);
RuleEndpoints.Map(api);
SettingsEndpoints.Map(api);
CoverageEndpoints.Map(api);
ScheduleEndpoints.Map(api);
UserEndpoints.Map(api);
DbEndpoints.Map(api);

// Unknown /api routes are 404s; everything else falls through to the single-page app.
app.MapFallback("/api/{**rest}", () => Results.NotFound()).AllowAnonymous();
app.MapFallbackToFile("index.html").AllowAnonymous();

app.Run();

// Brings both databases up to date:
//   1. admin.db's own migrations.
//   2. When oncall.db (not a new one) has migrations to apply, a snapshot of it first: "Auto before migration to vN".
//   3. Users still in oncall.db (from before migration 0010) are copied to admin.db, once.
//   4. oncall.db's migrations; 0010 drops its app_user.
static void PrepareDatabases(WebApplication app, Db oncall, Db admin)
{
    var log = app.Services.GetRequiredService<ILogger<Program>>();
    Migrator.Migrate(admin, MigrationSet.Admin);
    if (Migrator.CurrentVersion(oncall) > 0 && Migrator.Pending(oncall).Count > 0)
    {
        var id = app.Services.GetRequiredService<SnapshotStore>().Take($"Auto before migration to v{Migrator.LatestVersion()}");
        log.LogInformation("Saved snapshot {Id} of oncall.db before migrating it", id);
    }
    var copied = app.Services.GetRequiredService<UserStore>().CopyUsersFrom(oncall);
    if (copied > 0) log.LogInformation("Copied {Count} users from oncall.db to admin.db", copied);
    Migrator.Migrate(oncall);
}

// With no users yet, the administrator from configuration (Auth:Username, Auth:PasswordHash) becomes the first one.
// Production refuses to start without a hash; Development falls back to admin / admin.
static void SeedFirstAdmin(UserStore users, BootstrapAdmin admin, IHostEnvironment env)
{
    if (users.Any()) return;
    var hash = admin.PasswordHash;
    if (string.IsNullOrWhiteSpace(hash))
    {
        if (!env.IsDevelopment())
            throw new InvalidOperationException(
                "There are no users and Auth:PasswordHash is not set. Generate one with: dotnet run --project src/OnCall.Api -- hash-password");
        hash = PasswordHash.Create("admin");
        Console.WriteLine($"WARNING: Auth:PasswordHash is not set; created the development login {admin.Username} / admin.");
    }
    users.Add(new UserInput(admin.Username, "Administrator", null, null, UserRole.Admin), hash);
}

/// <summary>Exposed for WebApplicationFactory in tests.</summary>
public partial class Program;
