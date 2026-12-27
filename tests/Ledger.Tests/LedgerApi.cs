using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ledger.Api.Background;
using Ledger.Api.Contracts;
using Ledger.Api.Data;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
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
        // Every test comes from the same address. RateLimitTests uses its own, lower limits.
        builder.UseSetting("RateLimits:RequestsPerMinute", "100000");
        builder.UseSetting("RateLimits:AuthPerMinute", "100000");
        builder.UseSetting("RateLimits:ImportsPerMinute", "100000");
        builder.ConfigureServices(services =>
        {
            // Password hashing is slow by design. Fewer rounds here, because every test signs in.
            services.Configure<PasswordHasherOptions>(o => o.IterationCount = 1000);
            // Tests run the background job themselves, so it never posts at a surprising moment.
            services.Remove(services.Single(s => s.ImplementationType == typeof(RecurringEntryWorker)));
        });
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

    /// <summary>A two-line entry that moves <paramref name="amount"/> between two accounts.</summary>
    protected static object Entry(string date, AccountResponse debit, AccountResponse credit, decimal amount) => new
    {
        date,
        description = "Test entry",
        lines = new object[]
        {
            new { accountId = debit.Id, side = "Debit", amount },
            new { accountId = credit.Id, side = "Credit", amount },
        },
    };

    /// <summary>Posts an entry with a new idempotency key, unless given one.</summary>
    protected Task<HttpResponseMessage> Post(object entry, string? key = null, HttpClient? client = null) =>
        (client ?? Client).SendAsync(new(HttpMethod.Post, "/api/journal-entries")
        {
            Headers = { { "Idempotency-Key", key ?? Guid.NewGuid().ToString() } },
            Content = JsonContent.Create(entry),
        });

    protected Task<HttpResponseMessage> Post(string date, AccountResponse debit, AccountResponse credit, decimal amount) =>
        Post(Entry(date, debit, credit, amount));

    protected async Task<JournalEntryResponse> Posted(
        string date, AccountResponse debit, AccountResponse credit, decimal amount) =>
        await Read<JournalEntryResponse>(await Post(date, debit, credit, amount), HttpStatusCode.Created);

    /// <summary>
    /// Makes requests (or anything else that writes) collide for certain. Sending them together isn't enough: one can
    /// finish before the next begins. So this locks the table against writes (reads still
    /// work), waits until every request has done its checks and is stuck at its write,
    /// then lets them all go.
    /// </summary>
    protected async Task<T[]> Collide<T>(string table, int count, Func<int, Task<T>> send)
    {
        await using var connection = new NpgsqlConnection(Api.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var lockTable = new NpgsqlCommand($"LOCK TABLE \"{table}\" IN SHARE MODE", connection))
            await lockTable.ExecuteNonQueryAsync();

        var requests = Enumerable.Range(0, count).Select(send).ToArray();

        await using var countWaiting = new NpgsqlCommand(
            $"SELECT count(*) FROM pg_locks WHERE NOT granted AND relation = '\"{table}\"'::regclass", connection);
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while ((long)(await countWaiting.ExecuteScalarAsync())! < count)
        {
            Assert.True(DateTime.UtcNow < deadline, "The requests never all reached their write.");
            await Task.Delay(20);
        }
        await transaction.RollbackAsync();
        return await Task.WhenAll(requests);
    }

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
