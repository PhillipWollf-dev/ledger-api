using Ledger.Api.Domain;
using Npgsql;

namespace Ledger.Tests;

/// <summary>Goes around the API with plain SQL, to prove the database protects itself.</summary>
public class DatabaseRulesTests(LedgerApi api) : ApiTest(api)
{
    private readonly string _connectionString = api.ConnectionString;

    [Theory]
    [InlineData(100, 100, true)]
    [InlineData(100, 99, false)]
    public async Task Only_balanced_entries_can_be_committed(int debit, int credit, bool accepted)
    {
        var debited = await CreateAccount(AccountType.Expense);
        var credited = await CreateAccount(AccountType.Asset);
        var sql = Entry(out var id) + Line(id, 1, debited.Id, "Debit", debit) + Line(id, 2, credited.Id, "Credit", credit);

        if (accepted) await Run(sql);
        else await AssertRejected(sql);
        Assert.Equal(accepted ? debit : 0m, await Balance(debited, "2026-01-01"));
    }

    [Fact]
    public async Task Entry_without_lines_is_rejected() => await AssertRejected(Entry(out _));

    [Fact]
    public async Task Changing_or_removing_one_line_is_rejected()
    {
        var debited = await CreateAccount(AccountType.Expense);
        var credited = await CreateAccount(AccountType.Asset);
        await Run(Entry(out var id) + Line(id, 1, debited.Id, "Debit", 10) + Line(id, 2, credited.Id, "Credit", 10));

        await AssertRejected($"""UPDATE "JournalLines" SET "Amount" = 11 WHERE "JournalEntryId" = '{id}' AND "LineNumber" = 1;""");
        await AssertRejected($"""DELETE FROM "JournalLines" WHERE "JournalEntryId" = '{id}' AND "LineNumber" = 1;""");
    }

    [Fact]
    public async Task Negative_amounts_are_rejected()
    {
        var account = await CreateAccount(AccountType.Asset);
        await AssertRejected(
            Entry(out var id) + Line(id, 1, account.Id, "Debit", -5) + Line(id, 2, account.Id, "Credit", -5));
    }

    // Only this file's own values go into these strings. Real code uses parameters.
    private static string Entry(out Guid id)
    {
        id = Guid.NewGuid();
        return $"""INSERT INTO "JournalEntries" VALUES ('{id}', '2026-01-01', 'Raw SQL', now());""";
    }

    private static string Line(Guid entry, int number, Guid account, string side, int amount) =>
        $"""INSERT INTO "JournalLines" VALUES ('{entry}', {number}, '{account}', '{side}', {amount});""";

    private async Task Run(string sql)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync(); // the balance trigger runs here
    }

    private async Task AssertRejected(string sql)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => Run(sql));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
    }
}
