namespace Ledger.Api.Background;

/// <summary>
/// Runs for as long as the app does and posts due entries every few minutes.
/// It keeps no state of its own: what's due is in the database, so a restart loses nothing.
/// </summary>
public class RecurringEntryWorker(
    RecurringEntryPoster poster, TimeProvider clock, ILogger<RecurringEntryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
                var posted = await poster.PostDueAsync(today, stoppingToken);
                if (posted > 0) logger.LogInformation("Posted {Count} recurring entries.", posted);
            }
            // An exception that escapes a BackgroundService shuts down the whole app. A
            // database that's briefly unreachable shouldn't: log it and try again next time.
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "The recurring entries run failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
