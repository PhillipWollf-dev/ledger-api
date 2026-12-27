using Ledger.Api.Auth;
using Ledger.Api.Contracts;
using Ledger.Api.Data;
using Ledger.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Services;

public class JournalService(LedgerDbContext db, CurrentUser user, TimeProvider clock)
{
    /// <summary>
    /// Posts an entry at most once per idempotency key. Sending the same request
    /// again returns the entry from the first time instead of posting a second one.
    /// </summary>
    public async Task<(JournalEntry Entry, bool Replayed)> PostAsync(
        PostJournalEntryRequest request, string idempotencyKey, CancellationToken ct)
    {
        var entry = JournalEntry.Create(
            user.RequiredId,
            request.Date,
            request.Description,
            [.. request.Lines.Select(l => new NewLine(l.AccountId, l.Side, l.Amount))],
            clock.GetUtcNow(),
            idempotencyKey);

        // The usual retry: the first attempt was saved but its response got lost.
        if (await FindByKeyAsync(idempotencyKey, ct) is { } earlier) return Replay(earlier, entry);

        // Only finds this user's accounts, so someone else's account looks the same as
        // one that doesn't exist.
        var accountIds = entry.Lines.Select(l => l.AccountId).Distinct().ToList();
        var known = await db.Accounts.Where(a => accountIds.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct);
        var missing = accountIds.Except(known).ToList();
        if (missing.Count > 0)
            throw new LedgerRuleException($"No such account: {string.Join(", ", missing)}.");

        // The entry, its lines and the audit event are saved in one database
        // transaction: either everything is stored or nothing is.
        db.JournalEntries.Add(entry);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        // The rare retry: both copies got past the check above at the same moment.
        // The unique index lets one in, and this is the other.
        catch (DbUpdateException e) when (e.IsUniqueViolation())
        {
            db.ChangeTracker.Clear(); // forget the copy that wasn't saved
            return Replay((await FindByKeyAsync(idempotencyKey, ct))!, entry);
        }
        return (entry, false);
    }

    private Task<JournalEntry?> FindByKeyAsync(string idempotencyKey, CancellationToken ct) =>
        Entries().SingleOrDefaultAsync(e => e.IdempotencyKey == idempotencyKey, ct);

    private static (JournalEntry, bool) Replay(JournalEntry earlier, JournalEntry requested) =>
        earlier.HasSameContentAs(requested)
            ? (earlier, true)
            : throw new LedgerRuleException(
                "This Idempotency-Key was already used for a different entry. Use a new key for each new entry.");

    /// <summary>
    /// Cancels an entry by posting its mirror image. The original stays as it was.
    /// </summary>
    /// <returns>
    /// The reversal, or null if there's no such entry. AlreadyReversedBy is set, and
    /// Reversal isn't, when someone got there first.
    /// </returns>
    public async Task<(JournalEntry? Reversal, Guid? AlreadyReversedBy)?> ReverseAsync(
        Guid id, ReverseJournalEntryRequest request, CancellationToken ct)
    {
        var original = await FindAsync(id, ct);
        if (original is null) return null;
        if (original.ReversedBy is not null) return (null, original.ReversedBy.Id);

        var reversal = original.CreateReversal(request.Date, request.Description, clock.GetUtcNow());
        db.JournalEntries.Add(reversal);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        // A unique index allows one reversal per entry, so this endpoint is safe to
        // retry without an idempotency key.
        catch (DbUpdateException e) when (e.IsUniqueViolation())
        {
            db.ChangeTracker.Clear();
            return (null, (await FindAsync(id, ct))!.ReversedBy!.Id);
        }
        return (reversal, null);
    }

    public Task<JournalEntry?> FindAsync(Guid id, CancellationToken ct) =>
        Entries().SingleOrDefaultAsync(e => e.Id == id, ct);

    /// <summary>Entries for reading, with everything a response needs.</summary>
    private IQueryable<JournalEntry> Entries() =>
        db.JournalEntries.AsNoTracking().Include(e => e.Lines).Include(e => e.ReversedBy);

    /// <summary>Newest first, optionally limited to a date range or one account.</summary>
    public async Task<JournalEntryPage> ListAsync(
        DateOnly? from, DateOnly? to, Guid? accountId, int page, int pageSize, CancellationToken ct)
    {
        var query = Entries();
        if (from is not null) query = query.Where(e => e.Date >= from);
        if (to is not null) query = query.Where(e => e.Date <= to);
        if (accountId is not null) query = query.Where(e => e.Lines.Any(l => l.AccountId == accountId));

        var total = await query.CountAsync(ct);
        var entries = await query
            .OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAt).ThenBy(e => e.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        return new JournalEntryPage(page, pageSize, total, [.. entries.Select(JournalEntryResponse.From)]);
    }
}
