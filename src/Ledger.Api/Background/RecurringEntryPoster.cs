using Ledger.Api.Auth;
using Ledger.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Background;

/// <summary>
/// Posts every recurring entry that is due. It's safe to run twice, on two
/// servers at once, or after being switched off for a week.
/// </summary>
public class RecurringEntryPoster(
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<RecurringEntryPoster> logger)
{
    /// <returns>How many entries were posted.</returns>
    public async Task<int> PostDueAsync(DateOnly today, CancellationToken ct)
    {
        List<(Guid Id, Guid UserId)> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            // The one place that looks across all users, so it reads nothing but ids.
            var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();
            var rows = await db.RecurringEntries.IgnoreQueryFilters()
                .Where(r => r.NextDate <= today)
                .OrderBy(r => r.NextDate).ThenBy(r => r.Id)
                .Select(r => new { r.Id, r.UserId })
                .ToListAsync(ct);
            due = [.. rows.Select(r => (r.Id, r.UserId))];
        }

        var posted = 0;
        foreach (var (id, userId) in due)
        {
            try
            {
                posted += await PostScheduleAsync(id, userId, today, ct);
            }
            // One broken schedule mustn't stop everyone else's. It stays due, so the next run retries it.
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError(e, "Couldn't post recurring entry {RecurringEntryId}.", id);
            }
        }
        return posted;
    }

    private async Task<int> PostScheduleAsync(Guid id, Guid userId, DateOnly today, CancellationToken ct)
    {
        // A fresh scope per schedule, acting as its owner, so the usual ownership filter applies.
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentUser>().ActAs(userId);
        var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();

        var schedule = await db.RecurringEntries.SingleAsync(r => r.Id == id, ct);
        var posted = 0;
        // A loop, because several dates can be due if the app was off.
        while (schedule.NextDate <= today)
        {
            db.JournalEntries.Add(schedule.MakeNextEntry(clock.GetUtcNow()));
            try
            {
                // One transaction: the entry is posted and the schedule moves on, or neither.
                await db.SaveChangesAsync(ct);
            }
            // The schedule changed since we read it: another server is posting it, or
            // its owner just stopped it. Either way it's no longer ours to post.
            catch (DbUpdateException e) when (e is DbUpdateConcurrencyException || e.IsUniqueViolation())
            {
                break;
            }
            posted++;
        }
        return posted;
    }
}
