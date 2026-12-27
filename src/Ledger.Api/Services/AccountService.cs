using Ledger.Api.Auth;
using Ledger.Api.Contracts;
using Ledger.Api.Data;
using Ledger.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ledger.Api.Services;

public class AccountService(LedgerDbContext db, CurrentUser user, TimeProvider clock)
{
    /// <returns>The new account, or null if this user already has one with that code.</returns>
    public async Task<Account?> CreateAsync(CreateAccountRequest request, CancellationToken ct)
    {
        var account = Account.Create(user.RequiredId, request.Code, request.Name, request.Type, clock.GetUtcNow());
        db.Accounts.Add(account);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        // Let the unique index decide. Checking first ("does this code exist?")
        // would let two requests at the same moment both pass the check.
        catch (DbUpdateException e) when (
            e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return null;
        }
        return account;
    }

    public Task<List<Account>> ListAsync(CancellationToken ct) =>
        db.Accounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync(ct);

    public Task<Account?> FindAsync(Guid id, CancellationToken ct) =>
        db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);

    /// <summary>
    /// Balances at the end of a day. They're added up from the journal lines
    /// every time and never stored, so a balance can't drift from its history.
    /// </summary>
    /// <param name="accountId">Only this account, or null for all of them.</param>
    public async Task<BalancesResponse> GetBalancesAsync(DateOnly? asOf, Guid? accountId, CancellationToken ct)
    {
        var date = asOf ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => accountId == null || a.Id == accountId)
            .OrderBy(a => a.Code)
            .ToListAsync(ct);

        var totals = await (
            from entry in db.JournalEntries
            from line in entry.Lines
            where entry.Date <= date && (accountId == null || line.AccountId == accountId)
            group line by new { line.AccountId, line.Side } into g
            select new { g.Key.AccountId, g.Key.Side, Total = g.Sum(l => l.Amount) }
        ).ToDictionaryAsync(t => (t.AccountId, t.Side), t => t.Total, ct);

        return new BalancesResponse(date, [.. accounts.Select(a =>
        {
            var debits = totals.GetValueOrDefault((a.Id, EntrySide.Debit));
            var credits = totals.GetValueOrDefault((a.Id, EntrySide.Credit));
            var balance = a.Type.NormalSide() == EntrySide.Debit ? debits - credits : credits - debits;
            return new AccountBalanceResponse(a.Id, a.Code, a.Name, a.Type, debits, credits, balance);
        })]);
    }
}
