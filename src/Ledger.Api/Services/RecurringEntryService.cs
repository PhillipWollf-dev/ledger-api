using Ledger.Api.Auth;
using Ledger.Api.Contracts;
using Ledger.Api.Data;
using Ledger.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Services;

/// <summary>What the user can do with schedules. RecurringEntryPoster does the posting.</summary>
public class RecurringEntryService(
    LedgerDbContext db, AccountService accounts, CurrentUser user, TimeProvider clock)
{
    /// <summary>Works like JournalService.PostAsync: the same key twice makes one schedule.</summary>
    public async Task<(RecurringEntry Schedule, bool Replayed)> CreateAsync(
        CreateRecurringEntryRequest request, string idempotencyKey, CancellationToken ct)
    {
        var schedule = RecurringEntry.Create(
            user.RequiredId, request.Description, request.DebitAccountId, request.CreditAccountId, request.Amount,
            request.Frequency, request.StartDate, request.EndDate, clock.GetUtcNow(), idempotencyKey);

        if (await FindByKeyAsync(idempotencyKey, ct) is { } earlier) return Replay(earlier, schedule);
        await accounts.RequireAsync([schedule.DebitAccountId, schedule.CreditAccountId], ct);

        db.RecurringEntries.Add(schedule);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.IsUniqueViolation())
        {
            db.ChangeTracker.Clear();
            return Replay((await FindByKeyAsync(idempotencyKey, ct))!, schedule);
        }
        return (schedule, false);
    }

    private Task<RecurringEntry?> FindByKeyAsync(string idempotencyKey, CancellationToken ct) =>
        db.RecurringEntries.AsNoTracking().SingleOrDefaultAsync(r => r.IdempotencyKey == idempotencyKey, ct);

    private static (RecurringEntry, bool) Replay(RecurringEntry earlier, RecurringEntry requested) =>
        earlier.HasSameContentAs(requested)
            ? (earlier, true)
            : throw new LedgerRuleException(
                "This Idempotency-Key was already used for a different schedule. Use a new key for each new one.");

    public Task<List<RecurringEntry>> ListAsync(CancellationToken ct) =>
        db.RecurringEntries.AsNoTracking().OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct);

    public Task<RecurringEntry?> FindAsync(Guid id, CancellationToken ct) =>
        db.RecurringEntries.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);

    /// <returns>The stopped schedule, or null if there's no such schedule.</returns>
    public async Task<RecurringEntry?> StopAsync(Guid id, CancellationToken ct)
    {
        while (true)
        {
            var schedule = await db.RecurringEntries.SingleOrDefaultAsync(r => r.Id == id, ct);
            if (schedule is null) return null;
            schedule.Stop(clock.GetUtcNow());
            try
            {
                await db.SaveChangesAsync(ct);
                return schedule;
            }
            // The background job posted an entry in the same instant. The user still
            // wants it stopped, so read the new version and try again.
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
            }
        }
    }
}
