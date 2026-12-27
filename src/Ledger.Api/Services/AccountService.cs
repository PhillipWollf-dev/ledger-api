using Ledger.Api.Auth;
using Ledger.Api.Contracts;
using Ledger.Api.Data;
using Ledger.Api.Domain;
using Microsoft.EntityFrameworkCore;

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
        catch (DbUpdateException e) when (e.IsUniqueViolation())
        {
            return null;
        }
        return account;
    }

    /// <summary>
    /// Throws if any of these isn't one of the user's accounts. Someone else's account
    /// looks the same as one that doesn't exist.
    /// </summary>
    public async Task RequireAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        var known = await db.Accounts.Where(a => wanted.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct);
        var missing = wanted.Except(known).ToList();
        if (missing.Count > 0)
            throw new LedgerRuleException($"No such account: {string.Join(", ", missing)}.");
    }

    public enum UpdateResult { Updated, NotFound, ChangedByAnother, CodeTaken }

    public async Task<(UpdateResult Result, Account? Account)> UpdateAsync(
        Guid id, UpdateAccountRequest request, CancellationToken ct)
    {
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == id, ct);
        if (account is null) return (UpdateResult.NotFound, null);
        // Changed since the caller read it.
        if (account.Version != request.Version) return (UpdateResult.ChangedByAnother, null);

        account.Update(request.Code, request.Name);
        try
        {
            // EF Core adds the version to the UPDATE: "WHERE Id = … AND xmin = …".
            await db.SaveChangesAsync(ct);
        }
        // No row matched, so it changed in the instant since we read it above.
        catch (DbUpdateConcurrencyException)
        {
            return (UpdateResult.ChangedByAnother, null);
        }
        catch (DbUpdateException e) when (e.IsUniqueViolation())
        {
            return (UpdateResult.CodeTaken, null);
        }
        return (UpdateResult.Updated, account);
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
        return new BalancesResponse(date, await GetTotalsAsync(from: null, date, accountId, ct));
    }

    /// <summary>
    /// Adds up the lines of every account, or just one, between two dates (both
    /// included). Without a start date the result is the balance at the end of <paramref name="to"/>.
    /// </summary>
    public async Task<IReadOnlyList<AccountBalanceResponse>> GetTotalsAsync(
        DateOnly? from, DateOnly to, Guid? accountId, CancellationToken ct)
    {
        var totals = await (
            from entry in db.JournalEntries
            from line in entry.Lines
            where (@from == null || entry.Date >= @from) && entry.Date <= to
                && (accountId == null || line.AccountId == accountId)
            group line by new { line.AccountId, line.Side } into g
            select new { g.Key.AccountId, g.Key.Side, Total = g.Sum(l => l.Amount) }
        ).ToDictionaryAsync(t => (t.AccountId, t.Side), t => t.Total, ct);

        // Accounts second, and they can't be deleted, so every total has its account. The
        // other way round, an account created between the two queries would be missing
        // here and its entry would make a report look unbalanced.
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => accountId == null || a.Id == accountId)
            .OrderBy(a => a.Code)
            .ToListAsync(ct);

        return [.. accounts.Select(a =>
        {
            var debits = totals.GetValueOrDefault((a.Id, EntrySide.Debit));
            var credits = totals.GetValueOrDefault((a.Id, EntrySide.Credit));
            var balance = a.Type.NormalSide() == EntrySide.Debit ? debits - credits : credits - debits;
            return new AccountBalanceResponse(a.Id, a.Code, a.Name, a.Type, debits, credits, balance);
        })];
    }
}
