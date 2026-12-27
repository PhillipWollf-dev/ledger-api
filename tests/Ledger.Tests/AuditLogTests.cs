using System.Net;
using System.Net.Http.Json;
using Ledger.Api.Contracts;
using Ledger.Api.Domain;

namespace Ledger.Tests;

public class AuditLogTests(LedgerApi api) : ApiTest(api)
{
    private async Task<IReadOnlyList<AuditEventResponse>> Log(string query = "") =>
        (await Client.GetFromJsonAsync<AuditLogPage>($"/api/audit-log?{query}", LedgerApi.Json))!.Items;

    [Fact]
    public async Task Every_change_is_recorded_newest_first()
    {
        var checking = await CreateAccount(AccountType.Asset, "Chekcing");
        var salary = await CreateAccount(AccountType.Income);
        await Client.PutAsJsonAsync($"/api/accounts/{checking.Id}",
            new { code = checking.Code, name = "Checking", version = checking.Version });
        var entry = await Posted("2026-01-01", checking, salary, 5m);
        var reversal = await Read<JournalEntryResponse>(
            await Client.PostAsJsonAsync($"/api/journal-entries/{entry.Id}/reverse", new { }), HttpStatusCode.Created);

        var log = await Log();
        // The reversal writes two events in one save, so compare those as a pair.
        Assert.Equal(
            [(AuditAction.EntryPosted, reversal.Id), (AuditAction.EntryReversed, entry.Id)],
            log.Take(2).Select(e => (e.Action, e.EntityId)).OrderBy(e => e.Action));
        Assert.Equal(
            [
                (AuditAction.EntryPosted, entry.Id),
                (AuditAction.AccountUpdated, checking.Id),
                (AuditAction.AccountCreated, salary.Id),
                (AuditAction.AccountCreated, checking.Id),
            ],
            log.Skip(2).Select(e => (e.Action, e.EntityId)));

        // Only the field that changed, with its old and new value.
        var change = Assert.Single(log.Single(e => e.Action == AuditAction.AccountUpdated).Changes!.Value.EnumerateObject());
        Assert.Equal("Name", change.Name);
        Assert.Equal("Chekcing", change.Value.GetProperty("from").GetString());
        Assert.Equal("Checking", change.Value.GetProperty("to").GetString());

        Assert.Equal(2, (await Log($"entityId={checking.Id}")).Count);
    }

    [Fact]
    public async Task Requests_that_change_nothing_leave_no_trace()
    {
        var (checking, salary) = (await CreateAccount(AccountType.Asset), await CreateAccount(AccountType.Income));
        var entry = Entry("2026-01-01", checking, salary, 5m);
        await Collide("JournalEntries", 6, _ => Post(entry, "one key"));                    // posts once
        await Post("2026-01-01", checking, salary with { Id = Guid.NewGuid() }, 5m);     // rejected
        await Client.PostAsJsonAsync("/api/accounts",                                    // duplicate code
            new { code = checking.Code, name = "Again", type = "Asset" });
        await Client.PutAsJsonAsync($"/api/accounts/{checking.Id}",                      // same values
            new { code = checking.Code, name = checking.Name, version = checking.Version });

        Assert.Equal(
            [AuditAction.EntryPosted, AuditAction.AccountCreated, AuditAction.AccountCreated],
            (await Log()).Select(e => e.Action));
    }
}
