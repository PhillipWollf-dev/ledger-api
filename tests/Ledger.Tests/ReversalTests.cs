using System.Net;
using System.Net.Http.Json;
using Ledger.Api.Contracts;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Tests;

public class ReversalTests(LedgerApi api) : ApiTest(api)
{
    private Task<HttpResponseMessage> Reverse(Guid id, object? body = null) =>
        Client.PostAsJsonAsync($"/api/journal-entries/{id}/reverse", body ?? new { });

    [Fact]
    public async Task Reversal_cancels_the_entry_from_its_own_date_and_keeps_the_original()
    {
        var (rent, checking) = (await CreateAccount(AccountType.Expense), await CreateAccount(AccountType.Asset));
        var original = await Posted("2026-01-01", rent, checking, 1200m);

        var reversal = await Read<JournalEntryResponse>(
            await Reverse(original.Id, new { date = "2026-02-01" }), HttpStatusCode.Created);

        Assert.Equal(original.Id, reversal.ReversesEntryId);
        Assert.Equal("Reversal of: Test entry", reversal.Description);
        Assert.Equal([EntrySide.Credit, EntrySide.Debit], reversal.Lines.Select(l => l.Side));
        Assert.Equal(1200m, await Balance(rent, "2026-01-31")); // January's report hasn't changed
        Assert.Equal(0m, await Balance(rent, "2026-02-01"));
        Assert.Equal(0m, await Balance(checking, "2026-02-01"));

        var reread = await Client.GetFromJsonAsync<JournalEntryResponse>(
            $"/api/journal-entries/{original.Id}", LedgerApi.Json);
        Assert.Equal(reversal.Id, reread!.ReversedByEntryId);
        Assert.Equal(original.Lines, reread.Lines);
    }

    [Fact]
    public async Task Reversing_many_times_at_once_happens_once()
    {
        var (rent, checking) = (await CreateAccount(AccountType.Expense), await CreateAccount(AccountType.Asset));
        var original = await Posted("2026-01-01", rent, checking, 10m);

        var responses = await Collide("JournalEntries", 8, _ => Reverse(original.Id));

        var reversal = await Read<JournalEntryResponse>(
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created), HttpStatusCode.Created);
        foreach (var response in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            var problem = await Read<ProblemDetails>(response, HttpStatusCode.Conflict);
            Assert.Contains(reversal.Id.ToString(), problem.Detail);
        }
        Assert.Equal(0m, await Balance(rent, "9999-12-31"));
    }

    [Fact]
    public async Task Reversal_cannot_be_reversed()
    {
        var (rent, checking) = (await CreateAccount(AccountType.Expense), await CreateAccount(AccountType.Asset));
        var original = await Posted("2026-01-01", rent, checking, 10m);
        var reversal = await Read<JournalEntryResponse>(await Reverse(original.Id), HttpStatusCode.Created);
        await Read<ProblemDetails>(await Reverse(reversal.Id), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Reversal_cannot_be_dated_before_the_original()
    {
        var (rent, checking) = (await CreateAccount(AccountType.Expense), await CreateAccount(AccountType.Asset));
        var original = await Posted("2026-01-15", rent, checking, 10m);
        await Read<ProblemDetails>(
            await Reverse(original.Id, new { date = "2026-01-14" }), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Unknown_entry_is_404() =>
        await Read<ProblemDetails>(await Reverse(Guid.NewGuid()), HttpStatusCode.NotFound);
}
