using Ledger.Api.Domain;
using Npgsql;

namespace Ledger.Tests;

/// <summary>Goes around the API with plain SQL, to prove the database protects itself.</summary>
public class DatabaseRulesTests(LedgerApi api) : ApiTest(api)
{
    [Theory]
    [InlineData(100, 100, true)]
    [InlineData(100, 99, false)]
    public async Task Only_balanced_entries_can_be_committed(int debit, int credit, bool accepted)
    {
        var debited = await CreateAccount(AccountType.Expense);
        var credited = await CreateAccount(AccountType.Asset);
        var sql = InsertEntry(out var id) + Line(id, 1, debited.Id, "Debit", debit) + Line(id, 2, credited.Id, "Credit", credit);

        if (accepted) await Run(sql);
        else await AssertRejected(sql);
        Assert.Equal(accepted ? debit : 0m, await Balance(debited, "2026-01-01"));
    }

    [Fact]
    public async Task Entry_without_lines_is_rejected() => await AssertRejected(InsertEntry(out _));

    [Theory]
    [InlineData("""UPDATE "JournalLines" SET "Amount" = 11""")]
    [InlineData("""DELETE FROM "JournalLines" """)]
    [InlineData("""UPDATE "JournalEntries" SET "Description" = 'Something else'""")]
    [InlineData("""DELETE FROM "JournalEntries" """)]
    [InlineData("""UPDATE "AuditEvents" SET "OccurredAt" = now()""")]
    [InlineData("""DELETE FROM "AuditEvents" """)]
    public async Task History_cannot_be_changed_or_deleted(string sql)
    {
        // Through the API, so there's at least one row in every table.
        await Posted("2026-01-01", await CreateAccount(AccountType.Expense), await CreateAccount(AccountType.Asset), 10);
        await AssertRejected(sql, PostgresErrorCodes.RestrictViolation);
    }

    [Fact]
    public async Task Negative_amounts_are_rejected()
    {
        var account = await CreateAccount(AccountType.Asset);
        await AssertRejected(
            InsertEntry(out var id) + Line(id, 1, account.Id, "Debit", -5) + Line(id, 2, account.Id, "Credit", -5));
    }

    // Only this file's own values go into these strings. Real code uses parameters.
    private string InsertEntry(out Guid id)
    {
        id = Guid.NewGuid();
        return $"""INSERT INTO "JournalEntries" ("Id", "UserId", "Date", "Description", "CreatedAt") VALUES ('{id}', '{User.Id}', '2026-01-01', 'Raw SQL', now());""";
    }

    private static string Line(Guid entry, int number, Guid account, string side, int amount) =>
        $"""INSERT INTO "JournalLines" VALUES ('{entry}', {number}, '{account}', '{side}', {amount});""";

    private async Task Run(string sql)
    {
        await using var connection = new NpgsqlConnection(Api.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync(); // the balance trigger runs here
    }

    private async Task AssertRejected(string sql, string errorCode = PostgresErrorCodes.CheckViolation)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => Run(sql));
        Assert.Equal(errorCode, error.SqlState);
    }
}
