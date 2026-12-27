using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ledger.Api.Contracts;
using Ledger.Api.Data;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Ledger.Tests;

/// <summary>
/// Runs the real API against a real, throwaway PostgreSQL in Docker, with the
/// real migrations. An in-memory fake would skip the constraints and trigger,
/// which are exactly what needs testing.
/// </summary>
public class LedgerApi : WebApplicationFactory<Program>, IAsyncLifetime
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>A fixed key, so tests can forge tokens and check they're refused.</summary>
    public const string JwtKey = "test-signing-key-that-is-long-enough-for-every-hmac-algorithm-1234";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public string ConnectionString => _postgres.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<LedgerDbContext>().Database.MigrateAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Ledger", ConnectionString);
        builder.UseSetting("Jwt:Key", JwtKey);
    }
}

/// <summary>Shares one API and database between the test classes, because starting them takes seconds.</summary>
[CollectionDefinition(Name)]
public class LedgerApiCollection : ICollectionFixture<LedgerApi>
{
    public const string Name = "Ledger API";
}

/// <summary>Shared helpers. Every test signs in as a brand-new user, so tests can't affect each other.</summary>
[Collection(LedgerApiCollection.Name)]
public abstract class ApiTest(LedgerApi api) : IAsyncLifetime
{
    protected const string Password = "a long test password";

    protected LedgerApi Api { get; } = api;
    protected UserResponse User { get; private set; } = null!;
    /// <summary>Signed in as <see cref="User"/>.</summary>
    protected HttpClient Client { get; private set; } = null!;

    public async Task InitializeAsync() => (Client, User) = await SignInAsNewUser();
    public Task DisposeAsync() => Task.CompletedTask;

    protected async Task<(HttpClient, UserResponse)> SignInAsNewUser()
    {
        var client = Api.CreateClient();
        var credentials = new { email = $"{Guid.NewGuid():N}@example.com", password = Password };
        var user = await Read<UserResponse>(
            await client.PostAsJsonAsync("/api/auth/register", credentials), HttpStatusCode.Created);
        var token = await Read<TokenResponse>(
            await client.PostAsJsonAsync("/api/auth/login", credentials), HttpStatusCode.OK);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return (client, user);
    }

    protected static string NewCode() => Guid.NewGuid().ToString("N")[..12];

    protected async Task<AccountResponse> CreateAccount(AccountType type, string name = "Test account")
    {
        var response = await Client.PostAsJsonAsync(
            "/api/accounts", new { code = NewCode(), name, type = type.ToString() });
        return await Read<AccountResponse>(response, HttpStatusCode.Created);
    }

    /// <summary>Posts a two-line entry that moves <paramref name="amount"/> between two accounts.</summary>
    protected Task<HttpResponseMessage> Post(string date, AccountResponse debit, AccountResponse credit, decimal amount) =>
        Client.PostAsJsonAsync("/api/journal-entries", new
        {
            date,
            description = "Test entry",
            lines = new object[]
            {
                new { accountId = debit.Id, side = "Debit", amount },
                new { accountId = credit.Id, side = "Credit", amount },
            },
        });

    protected async Task<decimal> Balance(AccountResponse account, string asOf) =>
        (await Client.GetFromJsonAsync<AccountBalanceResponse>(
            $"/api/accounts/{account.Id}/balance?asOf={asOf}", LedgerApi.Json))!.Balance;

    protected static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, LedgerApi.Json)!;
    }
}
