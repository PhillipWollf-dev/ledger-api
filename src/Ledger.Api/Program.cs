using System.Text.Json;
using System.Text.Json.Serialization;
using Ledger.Api;
using Ledger.Api.Auth;
using Ledger.Api.Background;
using Ledger.Api.Data;
using Ledger.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

// Nothing here needs more. The default is 30 MB.
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 2 * ImportService.MaxFileBytes);

// ---- Services (dependency injection) ----

builder.Services.AddDbContext<LedgerDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Ledger")
        ?? throw new InvalidOperationException("Connection string 'Ledger' is not set.")));

// Scoped = one per HTTP request, the same lifetime as the DbContext they use.
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<JournalService>();
builder.Services.AddScoped<RecurringEntryService>();
builder.Services.AddScoped<ImportService>();
builder.Services.AddScoped<ReportService>();
builder.Services.AddSingleton<TimeProvider, DatabaseClock>();

// Lives as long as the app, so it makes its own scope for each piece of work.
builder.Services.AddSingleton<RecurringEntryPoster>();
builder.Services.AddHostedService<RecurringEntryWorker>();

// Identity stores users and checks passwords. JWT carries "who you are" on each request.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddIdentityCore<AppUser>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.User.AllowedUserNameCharacters = ""; // the user name is the email, which has its own check
        o.Password.RequiredLength = 12;
        o.Password.RequireDigit = o.Password.RequireLowercase = false;
        o.Password.RequireUppercase = o.Password.RequireNonAlphanumeric = false;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
    })
    .AddEntityFrameworkStores<LedgerDbContext>()
    .AddSignInManager();

var jwt = JwtOptions.Load(builder.Configuration, builder.Environment);
builder.Services.AddSingleton(jwt);
builder.Services.AddSingleton<TokenService>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false; // keep the claim called "sub" instead of renaming it
    o.TokenValidationParameters = jwt.ValidationParameters;
});
// Locked by default: an endpoint needs a token unless it says [AllowAnonymous].
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

builder.Services.AddLedgerRateLimits(builder.Configuration);

builder.Services.AddControllers().AddJsonOptions(o => ConfigureJson(o.JsonSerializerOptions));
builder.Services.ConfigureHttpJsonOptions(o => ConfigureJson(o.SerializerOptions)); // used by the OpenAPI document
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<LedgerRuleExceptionHandler>();
builder.Services.AddOpenApi(o => o.AddDocumentTransformer((document, _, _) =>
{
    // Gives Swagger its "Authorize" button.
    document.Components ??= new OpenApiComponents();
    document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
    document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Paste the accessToken from POST /api/auth/login.",
    };
    document.Security = [new() { [new OpenApiSecuritySchemeReference("Bearer", document)] = [] }];
    return Task.CompletedTask;
}));

var app = builder.Build();

// Handy for one small app. With several servers, or a database user that shouldn't be
// allowed to change tables, run the migrations as a separate deployment step instead.
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<LedgerDbContext>().Database.MigrateAsync();
}

// ---- Middleware pipeline: runs in this order for every request ----

app.UseExceptionHandler(new ExceptionHandlerOptions
{
    // The server refuses some requests by throwing, such as a body that's too big. That's 413, not our 500.
    StatusCodeSelector = e => e is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError,
});
app.UseStatusCodePages(); // gives bare 404s and similar a JSON body too

if (!app.Environment.IsDevelopment())
{
    app.UseHsts(); // tells browsers to only ever use HTTPS here
    app.UseHttpsRedirection();
}
app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "Ledger API")); // /swagger

app.UseAuthentication(); // who are you? (reads the token)
app.UseRateLimiter();    // are you asking too often? (needs to know who you are)
app.UseAuthorization();  // are you allowed in?

app.MapControllers();
app.MapOpenApi().AllowAnonymous();
app.MapGet("/", () => Results.Redirect("/swagger")).AllowAnonymous().ExcludeFromDescription();
app.MapGet("/health", async (LedgerDbContext db, CancellationToken ct) =>
        await db.Database.CanConnectAsync(ct)
            ? Results.Ok(new { status = "Healthy" })
            : Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, detail: "The database can't be reached."))
    .AllowAnonymous().ExcludeFromDescription();

app.Run();

static void ConfigureJson(JsonSerializerOptions json)
{
    // "Debit", not 0. Numbers are refused so an unknown value can't slip in.
    json.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
    json.NumberHandling = JsonNumberHandling.Strict;
}

/// <summary>Public so the integration tests can start the real app.</summary>
public partial class Program;
