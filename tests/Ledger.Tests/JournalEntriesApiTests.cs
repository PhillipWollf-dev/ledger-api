using System.Net;
using System.Net.Http.Json;
using System.Text;
using Ledger.Api.Contracts;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Tests;

public class JournalEntriesApiTests(LedgerApi api) : ApiTest(api)
{
    [Fact]
    public async Task Balances_follow_the_entries_and_the_date()
    {
        var checking = await CreateAccount(AccountType.Asset);
        var card = await CreateAccount(AccountType.Liability);
        var salary = await CreateAccount(AccountType.Income);
        var food = await CreateAccount(AccountType.Expense);

        await Read<JournalEntryResponse>(await Post("2026-01-01", checking, salary, 3000m), HttpStatusCode.Created);
        await Read<JournalEntryResponse>(await Post("2026-01-10", food, card, 45.67m), HttpStatusCode.Created);
        await Read<JournalEntryResponse>(await Post("2026-01-20", card, checking, 45.67m), HttpStatusCode.Created);

        Assert.Equal(0m, await Balance(checking, "2025-12-31"));
        Assert.Equal(3000m, await Balance(checking, "2026-01-01")); // the day itself counts
        Assert.Equal(3000m, await Balance(salary, "2026-01-31"));   // income grows with credits
        Assert.Equal(45.67m, await Balance(card, "2026-01-19"));    // owed before paying it off
        Assert.Equal(0m, await Balance(card, "2026-01-20"));
        Assert.Equal(2954.33m, await Balance(checking, "2026-01-20"));
        Assert.Equal(45.67m, await Balance(food, "2026-01-20"));
    }

    [Fact]
    public async Task Overdrawn_asset_has_a_negative_balance()
    {
        var checking = await CreateAccount(AccountType.Asset);
        var rent = await CreateAccount(AccountType.Expense);
        await Post("2026-02-01", rent, checking, 1200m);
        Assert.Equal(-1200m, await Balance(checking, "2026-02-01"));
    }

    [Fact]
    public async Task All_balances_include_unused_accounts_and_total_debits_equal_total_credits()
    {
        var checking = await CreateAccount(AccountType.Asset);
        var salary = await CreateAccount(AccountType.Income);
        var unused = await CreateAccount(AccountType.Equity);
        await Post("2026-01-05", checking, salary, 10.10m);

        var all = await Client.GetFromJsonAsync<BalancesResponse>(
            "/api/accounts/balances?asOf=2026-12-31", LedgerApi.Json);

        Assert.Equal(10.10m, all!.Accounts.Single(a => a.AccountId == checking.Id).Balance);
        Assert.Equal(0m, all.Accounts.Single(a => a.AccountId == unused.Id).Balance);
        Assert.Equal(all.Accounts.Sum(a => a.TotalDebits), all.Accounts.Sum(a => a.TotalCredits));
    }

    [Fact]
    public async Task Unbalanced_entry_is_422_and_nothing_is_saved()
    {
        var checking = await CreateAccount(AccountType.Asset);
        var rent = await CreateAccount(AccountType.Expense);

        var response = await Post(new
        {
            date = "2026-01-01",
            description = "Off by a cent",
            lines = new object[]
            {
                new { accountId = rent.Id, side = "Debit", amount = 100.00m },
                new { accountId = checking.Id, side = "Credit", amount = 99.99m },
            },
        });

        var problem = await Read<ProblemDetails>(response, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("Debits are 100.00 and credits are 99.99", problem.Detail);
        Assert.Equal(0m, await Balance(rent, "2026-12-31"));
        Assert.Empty((await List($"accountId={rent.Id}")).Items);
    }

    [Fact]
    public async Task Unknown_account_in_an_entry_is_422()
    {
        var checking = await CreateAccount(AccountType.Asset);
        var ghost = checking with { Id = Guid.NewGuid() };
        var problem = await Read<ProblemDetails>(
            await Post("2026-01-01", ghost, checking, 5m), HttpStatusCode.UnprocessableEntity);
        Assert.Contains(ghost.Id.ToString(), problem.Detail);
    }

    [Theory]
    [InlineData("""{ "date": "2026-01-01", "description": "x", "lines": [null, null] }""")]
    [InlineData("""{ "date": "2026-01-01", "description": "x", "lines": null }""")]
    [InlineData("""{ "date": "2026-02-30", "description": "No such day", "lines": [] }""")]
    [InlineData("""{ "description": "No date", "lines": [] }""")]
    public async Task Malformed_request_is_400(string json)
    {
        var response = await Client.SendAsync(new(HttpMethod.Post, "/api/journal-entries")
        {
            Headers = { { "Idempotency-Key", "a key" } }, // so the body is the only thing wrong
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });
        await Read<ProblemDetails>(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Entry_can_be_fetched_with_its_lines_in_order()
    {
        var checking = await CreateAccount(AccountType.Asset);
        var salary = await CreateAccount(AccountType.Income);
        var response = await Post("2026-03-01", checking, salary, 12.5m);
        var posted = await Read<JournalEntryResponse>(response, HttpStatusCode.Created);

        var fetched = await Client.GetFromJsonAsync<JournalEntryResponse>(response.Headers.Location, LedgerApi.Json);
        Assert.Equal(new DateOnly(2026, 3, 1), fetched!.Date);
        Assert.Equal(posted.Lines, fetched.Lines);
    }

    [Fact]
    public async Task List_is_newest_first_and_can_be_filtered_and_paged()
    {
        var checking = await CreateAccount(AccountType.Asset);
        var salary = await CreateAccount(AccountType.Income);
        foreach (var date in new[] { "2026-01-01", "2026-03-01", "2026-02-01" })
            await Post(date, checking, salary, 1m);

        var firstPage = await List($"accountId={checking.Id}&pageSize=2");
        Assert.Equal(3, firstPage.TotalCount);
        Assert.Equal([new(2026, 3, 1), new(2026, 2, 1)], firstPage.Items.Select(e => e.Date));
        Assert.All(firstPage.Items, e => Assert.Equal(2, e.Lines.Count)); // both sides, not just the filtered account

        var secondPage = await List($"accountId={checking.Id}&pageSize=2&page=2");
        Assert.Equal([new(2026, 1, 1)], secondPage.Items.Select(e => e.Date));

        var february = await List($"accountId={checking.Id}&from=2026-02-01&to=2026-02-28");
        Assert.Equal([new(2026, 2, 1)], february.Items.Select(e => e.Date));
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=101")]
    [InlineData("from=yesterday")]
    public async Task Bad_list_parameters_are_400(string query) =>
        await Read<ProblemDetails>(await Client.GetAsync($"/api/journal-entries?{query}"), HttpStatusCode.BadRequest);

    [Theory]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Posted_entries_cannot_be_changed_through_the_api(string method)
    {
        var response = await Client.SendAsync(new(new HttpMethod(method), $"/api/journal-entries/{Guid.NewGuid()}"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    private async Task<JournalEntryPage> List(string query) =>
        (await Client.GetFromJsonAsync<JournalEntryPage>($"/api/journal-entries?{query}", LedgerApi.Json))!;
}
