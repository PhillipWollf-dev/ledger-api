using System.Net;
using System.Net.Http.Json;
using Ledger.Api.Contracts;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Tests;

/// <summary>A retried request must never post twice.</summary>
public class IdempotencyTests(LedgerApi api) : ApiTest(api)
{
    [Fact]
    public async Task Retrying_returns_the_first_entry_and_posts_nothing_new()
    {
        var (checking, salary) = (await CreateAccount(AccountType.Asset), await CreateAccount(AccountType.Income));
        var entry = Entry("2026-01-01", checking, salary, 100m);

        var firstResponse = await Post(entry, "key-1");
        var retryResponse = await Post(entry, "key-1");
        var first = await Read<JournalEntryResponse>(firstResponse, HttpStatusCode.Created);
        var retry = await Read<JournalEntryResponse>(retryResponse, HttpStatusCode.Created);

        Assert.Equal((first.Id, first.CreatedAt), (retry.Id, retry.CreatedAt));
        Assert.Equal(first.Lines, retry.Lines);
        Assert.False(firstResponse.Headers.Contains("Idempotency-Replayed"));
        Assert.True(retryResponse.Headers.Contains("Idempotency-Replayed"));
        Assert.Equal(100m, await Balance(checking, "2026-01-01"));
    }

    [Fact]
    public async Task Same_request_many_times_at_once_posts_one_entry()
    {
        var (checking, salary) = (await CreateAccount(AccountType.Asset), await CreateAccount(AccountType.Income));
        var entry = Entry("2026-01-01", checking, salary, 100m);

        var responses = await Collide("JournalEntries", 10, _ => Post(entry, "same-key"));

        var ids = new HashSet<Guid>();
        foreach (var response in responses)
            ids.Add((await Read<JournalEntryResponse>(response, HttpStatusCode.Created)).Id);
        Assert.Single(ids);
        Assert.Single(responses, r => !r.Headers.Contains("Idempotency-Replayed"));
        Assert.Equal(100m, await Balance(checking, "2026-01-01"));
    }

    [Fact]
    public async Task Reusing_a_key_for_a_different_entry_is_422()
    {
        var (checking, salary) = (await CreateAccount(AccountType.Asset), await CreateAccount(AccountType.Income));
        await Post(Entry("2026-01-01", checking, salary, 100m), "key-1");

        foreach (var different in new[]
        {
            Entry("2026-01-01", checking, salary, 200m),
            Entry("2026-01-02", checking, salary, 100m),
            Entry("2026-01-01", salary, checking, 100m),
        })
        {
            var problem = await Read<ProblemDetails>(await Post(different, "key-1"), HttpStatusCode.UnprocessableEntity);
            Assert.Contains("already used for a different entry", problem.Detail);
        }
        Assert.Equal(100m, await Balance(checking, "2026-12-31"));
    }

    [Fact]
    public async Task Rejected_request_does_not_use_up_its_key()
    {
        var (checking, salary) = (await CreateAccount(AccountType.Asset), await CreateAccount(AccountType.Income));
        var ghost = salary with { Id = Guid.NewGuid() };
        await Read<ProblemDetails>(
            await Post(Entry("2026-01-01", checking, ghost, 5m), "key-1"), HttpStatusCode.UnprocessableEntity);
        await Read<JournalEntryResponse>(
            await Post(Entry("2026-01-01", checking, salary, 5m), "key-1"), HttpStatusCode.Created);
    }

    [Fact]
    public async Task Two_users_can_use_the_same_key()
    {
        var (checking, salary) = (await CreateAccount(AccountType.Asset), await CreateAccount(AccountType.Income));
        await Read<JournalEntryResponse>(
            await Post(Entry("2026-01-01", checking, salary, 5m), "1"), HttpStatusCode.Created);

        var (other, _) = await SignInAsNewUser();
        async Task<AccountResponse> Theirs(string code, string type) => await Read<AccountResponse>(
            await other.PostAsJsonAsync("/api/accounts", new { code, name = "Theirs", type }), HttpStatusCode.Created);
        var response = await Post(
            Entry("2026-01-01", await Theirs("1", "Asset"), await Theirs("2", "Income"), 7m), "1", other);

        await Read<JournalEntryResponse>(response, HttpStatusCode.Created);
        Assert.False(response.Headers.Contains("Idempotency-Replayed"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("too long")]
    public async Task Missing_or_oversized_key_is_400(string? key)
    {
        var (checking, salary) = (await CreateAccount(AccountType.Asset), await CreateAccount(AccountType.Income));
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/journal-entries")
        {
            Content = JsonContent.Create(Entry("2026-01-01", checking, salary, 5m)),
        };
        if (key is not null) request.Headers.Add("Idempotency-Key", key == "too long" ? new string('x', 101) : key);
        await Read<ProblemDetails>(await Client.SendAsync(request), HttpStatusCode.BadRequest);
    }
}
