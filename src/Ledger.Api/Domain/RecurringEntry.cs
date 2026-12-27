namespace Ledger.Api.Domain;

public enum Frequency { Weekly, Monthly, Yearly }

/// <summary>
/// A schedule, such as "rent, 1200, on the 1st of every month". It isn't money
/// itself: the background job posts a normal journal entry on each date.
/// </summary>
public class RecurringEntry
{
    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Description { get; private set; } = null!;
    public Guid DebitAccountId { get; private set; }
    public Guid CreditAccountId { get; private set; }
    public decimal Amount { get; private set; }
    public Frequency Frequency { get; private set; }
    public DateOnly StartDate { get; private set; }
    /// <summary>The last day an entry may be posted for. Null means no end.</summary>
    public DateOnly? EndDate { get; private set; }
    public int PostedCount { get; private set; }
    /// <summary>The next date to post for. Null when the schedule has ended or was stopped.</summary>
    public DateOnly? NextDate { get; private set; }
    public DateTimeOffset? StoppedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string IdempotencyKey { get; private set; } = null!;

    private RecurringEntry() { } // EF Core creates objects through this.

    public static RecurringEntry Create(
        Guid userId, string description, Guid debitAccountId, Guid creditAccountId, decimal amount,
        Frequency frequency, DateOnly startDate, DateOnly? endDate, DateTimeOffset now, string idempotencyKey)
    {
        // Dates in the past are posted straight away, so a typo like 1926 would flood the books.
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (startDate < today.AddYears(-1) || startDate > today.AddYears(10))
            throw new LedgerRuleException("The start date must be within the last year or the next 10 years.");
        if (endDate < startDate)
            throw new LedgerRuleException("The end date can't be before the start date.");

        // Build the first entry now and throw it away: if it would be refused, say so
        // today instead of failing every night in the background.
        var trial = JournalEntry.Transfer(
            userId, startDate, description, debitAccountId, creditAccountId, amount, now);

        return new RecurringEntry
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Description = trial.Description,
            DebitAccountId = debitAccountId,
            CreditAccountId = creditAccountId,
            Amount = amount,
            Frequency = frequency,
            StartDate = startDate,
            EndDate = endDate,
            NextDate = startDate,
            CreatedAt = now,
            IdempotencyKey = idempotencyKey,
        };
    }

    /// <summary>Makes the entry for <see cref="NextDate"/> and moves the schedule on. Save both together.</summary>
    public JournalEntry MakeNextEntry(DateTimeOffset now)
    {
        if (NextDate is not { } date) throw new InvalidOperationException("This schedule has ended.");
        var entry = JournalEntry.Transfer(
            UserId, date, Description, DebitAccountId, CreditAccountId, Amount, now, recurringEntryId: Id);

        PostedCount++;
        var next = DateOf(PostedCount);
        NextDate = next > EndDate ? null : next;
        return entry;
    }

    /// <summary>
    /// Always counted from the start date. Adding a month to the previous date
    /// would drift: 31 Jan, 28 Feb, then 28 Mar for ever.
    /// </summary>
    private DateOnly DateOf(int number) => Frequency switch
    {
        Frequency.Weekly => StartDate.AddDays(7 * number),
        Frequency.Monthly => StartDate.AddMonths(number),
        Frequency.Yearly => StartDate.AddYears(number),
        _ => throw new InvalidOperationException($"Unknown frequency {Frequency}."),
    };

    /// <summary>Entries already posted stay. Does nothing if the schedule has ended.</summary>
    public void Stop(DateTimeOffset now)
    {
        if (NextDate is null) return;
        NextDate = null;
        StoppedAt = now;
    }

    public bool HasSameContentAs(RecurringEntry other) =>
        (Description, DebitAccountId, CreditAccountId, Amount, Frequency, StartDate, EndDate)
        == (other.Description, other.DebitAccountId, other.CreditAccountId, other.Amount,
            other.Frequency, other.StartDate, other.EndDate);
}
