using System.Net;
using System.Net.Http.Json;
using Ledger.Api.Contracts;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Tests;

public class ConcurrencyTests(LedgerApi api) : ApiTest(api)
{
    private Task<HttpResponseMessage> Update(AccountResponse account, string name, string? code = null) =>
        Client.PutAsJsonAsync(
            $"/api/accounts/{account.Id}", new { code = code ?? account.Code, name, version = account.Version });

    private async Task<AccountResponse> Get(Guid id) =>
        (await Client.GetFromJsonAsync<AccountResponse>($"/api/accounts/{id}", LedgerApi.Json))!;

    [Fact]
    public async Task Update_from_an_old_version_is_409_and_changes_nothing()
    {
        var asIReadIt = await CreateAccount(AccountType.Asset, "Chekcing");
        var first = await Read<AccountResponse>(await Update(asIReadIt, "Checking"), HttpStatusCode.OK);
        Assert.NotEqual(asIReadIt.Version, first.Version);

        await Read<ProblemDetails>(await Update(asIReadIt, "Savings"), HttpStatusCode.Conflict);
        Assert.Equal("Checking", (await Get(asIReadIt.Id)).Name);

        await Read<AccountResponse>(await Update(first, "Savings"), HttpStatusCode.OK); // fine from the new one
    }

    [Fact]
    public async Task Of_many_updates_at_once_from_one_version_only_one_wins()
    {
        var account = await CreateAccount(AccountType.Asset);
        var responses = await Collide("Accounts", 10, i => Update(account, $"Name {i}"));

        var winner = await Read<AccountResponse>(
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK), HttpStatusCode.OK);
        Assert.Equal(9, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(winner, await Get(account.Id));
    }

    [Fact]
    public async Task Taking_another_accounts_code_is_409()
    {
        var (a, b) = (await CreateAccount(AccountType.Asset), await CreateAccount(AccountType.Asset));
        var problem = await Read<ProblemDetails>(await Update(b, "B", code: a.Code), HttpStatusCode.Conflict);
        Assert.Contains("already exists", problem.Detail);
    }

    [Fact]
    public async Task Update_without_a_version_is_400()
    {
        var account = await CreateAccount(AccountType.Asset);
        await Read<ProblemDetails>(
            await Client.PutAsJsonAsync($"/api/accounts/{account.Id}", new { code = "1", name = "x" }),
            HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Many_entries_at_once_to_the_same_accounts_all_count()
    {
        // The classic bug: two requests read "100", both add 10, both write "110".
        // Balances are summed from the lines, so there's no stored total to overwrite.
        var (checking, salary) = (await CreateAccount(AccountType.Asset), await CreateAccount(AccountType.Income));
        var responses = await Collide(
            "JournalEntries", 25, i => Post("2026-01-01", checking, salary, (i + 1) / 100m));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(3.25m, await Balance(checking, "2026-01-01")); // 0.01 + 0.02 + … + 0.25
        Assert.Equal(3.25m, await Balance(salary, "2026-01-01"));
    }
}
