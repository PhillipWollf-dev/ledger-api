namespace Ledger.Api.Data;

/// <summary>
/// The current time, to the microsecond. .NET counts in tenths of a microsecond but
/// PostgreSQL doesn't store that digit, so without this a time in the response to a
/// save would differ slightly from the same time read back later.
/// </summary>
public class DatabaseClock : TimeProvider
{
    public override DateTimeOffset GetUtcNow()
    {
        var now = base.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
