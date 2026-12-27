using System.Net;
using System.Net.Http.Json;
using Ledger.Api.Contracts;
using Ledger.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ledger.Tests;

/// <summary>What matters once strangers can reach the API.</summary>
public class HostingTests(LedgerApi api) : ApiTest(api)
{
    /// <summary>The same app and database, with other settings.</summary>
    private WebApplicationFactory<Program> With(params (string Key, string Value)[] settings) =>
        Api.WithWebHostBuilder(b => { foreach (var (key, value) in settings) b.UseSetting(key, value); });

    [Fact]
    public async Task Too_many_logins_from_one_address_are_429_even_for_different_accounts()
    {
        await using var app = With(("RateLimits:AuthPerMinute", "3"));
        var client = app.CreateClient();
        Task<HttpResponseMessage> Login(int i) =>
            client.PostAsJsonAsync("/api/auth/login", new { email = $"{i}@example.com", password = "a wrong password" });

        for (var i = 0; i < 3; i++) await Read<ProblemDetails>(await Login(i), HttpStatusCode.Unauthorized);
        var refused = await Login(4);
        await Read<ProblemDetails>(refused, HttpStatusCode.TooManyRequests);
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
    }

    [Fact]
    public async Task One_user_hitting_the_limit_does_not_block_another()
    {
        await using var app = With(("RateLimits:RequestsPerMinute", "3"));
        HttpClient As(HttpClient signedIn)
        {
            var client = app.CreateClient();
            client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
            return client;
        }
        var (other, _) = await SignInAsNewUser();
        var (busy, calm) = (As(Client), As(other));

        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await busy.GetAsync("/api/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await busy.GetAsync("/api/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await calm.GetAsync("/api/accounts")).StatusCode);
    }

    [Fact]
    public async Task Imports_have_their_own_lower_limit()
    {
        await using var app = With(("RateLimits:ImportsPerMinute", "1"));
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = Client.DefaultRequestHeaders.Authorization;
        Task<HttpResponseMessage> Upload() => client.PostAsync(
            "/api/imports", new MultipartFormDataContent { { new ByteArrayContent([]), "file", "x.csv" } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Upload()).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Upload()).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/accounts")).StatusCode);
    }

    [Fact]
    public async Task Body_that_is_too_big_is_413()
    {
        // On the real web server, because the in-memory one has no size limit.
        await using var app = With();
        app.UseKestrel(0); // 0 = any free port
        app.StartServer();
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = Client.DefaultRequestHeaders.Authorization;
        // Ask before sending, so the server can say no without reading 3 MB first.
        client.DefaultRequestHeaders.ExpectContinue = true;

        var response = await client.PostAsJsonAsync(
            "/api/accounts", new { code = "1", name = new string('x', 3_000_000), type = "Asset" });
        await Read<ProblemDetails>(response, HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task Health_reports_whether_the_database_can_be_reached()
    {
        Assert.Equal(HttpStatusCode.OK, (await Api.CreateClient().GetAsync("/health")).StatusCode);

        await using var broken = With(("ConnectionStrings:Ledger", "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x"));
        var body = await (await broken.CreateClient().GetAsync("/health")).Content.ReadAsStringAsync();
        Assert.Contains("503", body);
        Assert.DoesNotContain("127.0.0.1", body); // no details about the server
    }

    [Fact]
    public async Task Migrate_on_startup_creates_the_tables_in_an_empty_database()
    {
        var connection = Api.ConnectionString.Replace("Database=postgres", $"Database=fresh_{Guid.NewGuid():N}");
        Assert.NotEqual(Api.ConnectionString, connection);
        await using var app = With(("ConnectionStrings:Ledger", connection), ("Database:MigrateOnStartup", "true"));

        var response = await app.CreateClient().PostAsJsonAsync(
            "/api/auth/register", new { email = "first@example.com", password = Password });
        await Read<UserResponse>(response, HttpStatusCode.Created);

        using var scope = app.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<LedgerDbContext>().Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Production_serves_the_docs_and_refuses_to_start_without_a_key()
    {
        await using var app = Api.WithWebHostBuilder(b => b.UseEnvironment("Production"));
        var client = app.CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false });
        Assert.Equal("/swagger", (await client.GetAsync("/")).Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/openapi/v1.json")).StatusCode);

        await using var noKey = Api.WithWebHostBuilder(b => b.UseEnvironment("Production").UseSetting("Jwt:Key", ""));
        Assert.Throws<InvalidOperationException>(() => noKey.CreateClient());
    }
}
