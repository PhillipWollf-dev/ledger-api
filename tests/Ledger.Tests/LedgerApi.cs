using System.Net;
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

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseSetting("ConnectionStrings:Ledger", ConnectionString);
}

/// <summary>Shares one API and database between the test classes, because starting them takes seconds.</summary>
[CollectionDefinition(Name)]
public class LedgerApiCollection : ICollectionFixture<LedgerApi>
{
    public const string Name = "Ledger API";
}

/// <summary>Shared helpers. Every test makes its own accounts, so tests can't affect each other.</summary>
[Collection(LedgerApiCollection.Name)]
public abstract class ApiTest(LedgerApi api)
{
    protected HttpClient Client { get; } = api.CreateClient();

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
