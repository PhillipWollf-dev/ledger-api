using Ledger.Api.Auth;
using Ledger.Api.Contracts;
using Ledger.Api.Data;
using Ledger.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Services;

public class JournalService(LedgerDbContext db, CurrentUser user, TimeProvider clock)
{
    public async Task<JournalEntry> PostAsync(PostJournalEntryRequest request, CancellationToken ct)
    {
        var entry = JournalEntry.Create(
            user.RequiredId,
            request.Date,
            request.Description,
            [.. request.Lines.Select(l => new NewLine(l.AccountId, l.Side, l.Amount))],
            clock.GetUtcNow());

        var accountIds = entry.Lines.Select(l => l.AccountId).Distinct().ToList();
        // Only finds this user's accounts, so someone else's account looks the same as
        // one that doesn't exist.
        var known = await db.Accounts.Where(a => accountIds.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct);
        var missing = accountIds.Except(known).ToList();
        if (missing.Count > 0)
            throw new LedgerRuleException($"No such account: {string.Join(", ", missing)}.");

        // The entry and all its lines are saved in one database transaction:
        // either everything is stored or nothing is.
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync(ct);
        return entry;
    }

    public Task<JournalEntry?> FindAsync(Guid id, CancellationToken ct) =>
        db.JournalEntries.AsNoTracking().Include(e => e.Lines).SingleOrDefaultAsync(e => e.Id == id, ct);

    /// <summary>Newest first, optionally limited to a date range or one account.</summary>
    public async Task<JournalEntryPage> ListAsync(
        DateOnly? from, DateOnly? to, Guid? accountId, int page, int pageSize, CancellationToken ct)
    {
        var query = db.JournalEntries.AsNoTracking();
        if (from is not null) query = query.Where(e => e.Date >= from);
        if (to is not null) query = query.Where(e => e.Date <= to);
        if (accountId is not null) query = query.Where(e => e.Lines.Any(l => l.AccountId == accountId));

        var total = await query.CountAsync(ct);
        var entries = await query
            .OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAt).ThenBy(e => e.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Include(e => e.Lines)
            .ToListAsync(ct);
        return new JournalEntryPage(page, pageSize, total, [.. entries.Select(JournalEntryResponse.From)]);
    }
}
