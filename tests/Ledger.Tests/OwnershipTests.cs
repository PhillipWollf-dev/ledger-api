using System.Net;
using System.Net.Http.Json;
using Ledger.Api.Contracts;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Tests;

/// <summary>Two signed-in users, each trying to reach the other's books.</summary>
public class OwnershipTests(LedgerApi api) : ApiTest(api)
{
    [Fact]
    public async Task Another_users_data_looks_like_it_does_not_exist()
    {
        var checking = await CreateAccount(AccountType.Asset);
        var salary = await CreateAccount(AccountType.Income);
        var entry = await Read<JournalEntryResponse>(
            await Post("2026-01-01", checking, salary, 100m), HttpStatusCode.Created);
        var schedule = await Read<RecurringEntryResponse>(
            await Client.SendAsync(new(HttpMethod.Post, "/api/recurring-entries")
            {
                Headers = { { "Idempotency-Key", "1" } },
                Content = JsonContent.Create(new
                {
                    description = "Mine",
                    debitAccountId = checking.Id,
                    creditAccountId = salary.Id,
                    amount = 1,
                    frequency = "Monthly",
                    startDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
                }),
            }), HttpStatusCode.Created);
        var (stranger, _) = await SignInAsNewUser();

        foreach (var url in new[]
        {
            $"/api/accounts/{checking.Id}",
            $"/api/accounts/{checking.Id}/balance",
            $"/api/journal-entries/{entry.Id}",
            $"/api/recurring-entries/{schedule.Id}",
        })
        {
            Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync(url)).StatusCode); // the owner can
            Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(url)).StatusCode);
        }

        await Read<ProblemDetails>(
            await stranger.PutAsJsonAsync(
                $"/api/accounts/{checking.Id}", new { code = "1", name = "Stolen", version = checking.Version }),
            HttpStatusCode.NotFound);
        await Read<ProblemDetails>(
            await stranger.PostAsJsonAsync($"/api/journal-entries/{entry.Id}/reverse", new { }),
            HttpStatusCode.NotFound);

        await Read<ProblemDetails>(
            await stranger.PostAsync($"/api/recurring-entries/{schedule.Id}/stop", null), HttpStatusCode.NotFound);
        Assert.Empty((await stranger.GetFromJsonAsync<List<RecurringEntryResponse>>(
            "/api/recurring-entries", LedgerApi.Json))!);

        var log = await stranger.GetFromJsonAsync<AuditLogPage>("/api/audit-log", LedgerApi.Json);
        Assert.Equal(0, log!.TotalCount);
        Assert.Empty((await stranger.GetFromJsonAsync<List<AccountResponse>>("/api/accounts", LedgerApi.Json))!);
        Assert.Empty((await stranger.GetFromJsonAsync<BalancesResponse>(
            "/api/accounts/balances?asOf=2026-12-31", LedgerApi.Json))!.Accounts);
        Assert.Empty((await stranger.GetFromJsonAsync<TrialBalanceResponse>(
            "/api/reports/trial-balance", LedgerApi.Json))!.Accounts);
        var income = await stranger.GetFromJsonAsync<IncomeStatementResponse>(
            "/api/reports/income-statement?from=2026-01-01&to=2026-12-31", LedgerApi.Json);
        Assert.Empty(income!.Income.Accounts);
        var sheet = await stranger.GetFromJsonAsync<BalanceSheetResponse>("/api/reports/balance-sheet", LedgerApi.Json);
        Assert.Equal((0m, 0m), (sheet!.Assets.Total, sheet.RetainedEarnings));

        foreach (var url in new[] { "/api/journal-entries", $"/api/journal-entries?accountId={checking.Id}" })
        {
            var page = await stranger.GetFromJsonAsync<JournalEntryPage>(url, LedgerApi.Json);
            Assert.Equal(0, page!.TotalCount);
            Assert.Empty(page.Items);
        }
    }

    [Fact]
    public async Task Nobody_can_post_to_another_users_account()
    {
        var victims = await CreateAccount(AccountType.Asset);
        var (stranger, _) = await SignInAsNewUser();
        var mine = await Read<AccountResponse>(
            await stranger.PostAsJsonAsync("/api/accounts", new { code = "1", name = "Mine", type = "Asset" }),
            HttpStatusCode.Created);

        var response = await Post(new
        {
            date = "2026-01-01",
            description = "Take the money",
            lines = new object[]
            {
                new { accountId = mine.Id, side = "Debit", amount = 100 },
                new { accountId = victims.Id, side = "Credit", amount = 100 },
            },
        }, client: stranger);

        var problem = await Read<ProblemDetails>(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal($"No such account: {victims.Id}.", problem.Detail);
        Assert.Equal(0m, await Balance(victims, "2026-12-31"));
    }

    [Fact]
    public async Task Two_users_can_use_the_same_account_code()
    {
        var body = new { code = "1000", name = "Checking", type = "Asset" };
        var (other, _) = await SignInAsNewUser();
        await Read<AccountResponse>(await Client.PostAsJsonAsync("/api/accounts", body), HttpStatusCode.Created);
        await Read<AccountResponse>(await other.PostAsJsonAsync("/api/accounts", body), HttpStatusCode.Created);
        await Read<ProblemDetails>(await Client.PostAsJsonAsync("/api/accounts", body), HttpStatusCode.Conflict);
    }
}
