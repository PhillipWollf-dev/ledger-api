using System.Globalization;

namespace Ledger.Api.Domain;

/// <summary>One line of a new entry, before it has been validated.</summary>
public readonly record struct NewLine(Guid AccountId, EntrySide Side, decimal Amount);

/// <summary>
/// One balanced movement of money. The only way to build one is
/// <see cref="Create"/>, so an unbalanced entry can't exist in memory. A
/// trigger in the database (see the migrations) enforces the same rule for
/// anything that writes without going through this class.
///
/// Once posted it never changes. A mistake is cancelled by a second entry
/// (<see cref="CreateReversal"/>), so the history shows both.
/// </summary>
public class JournalEntry
{
    public const int MaxDescriptionLength = 200;
    public const int MaxIdempotencyKeyLength = 100;
    public const int MaxLines = 100;
    public const decimal MaxAmount = 999_999_999_999.99m;

    private readonly List<JournalLine> _lines = [];

    public Guid Id { get; private set; }
    /// <summary>Whose books this entry is in.</summary>
    public Guid UserId { get; private set; }
    /// <summary>The day it counts for in reports. A date, not a time.</summary>
    public DateOnly Date { get; private set; }
    public string Description { get; private set; } = null!;
    /// <summary>When it was recorded, which can be later than <see cref="Date"/>.</summary>
    public DateTimeOffset CreatedAt { get; private set; }
    /// <summary>The caller's unique id for the request that posted this. Null on reversals.</summary>
    public string? IdempotencyKey { get; private set; }
    /// <summary>The entry this one cancels, if it's a reversal.</summary>
    public Guid? ReversesEntryId { get; private set; }
    /// <summary>The entry that cancels this one, if there is one.</summary>
    public JournalEntry? ReversedBy { get; private set; }
    /// <summary>The schedule that posted this, if one did.</summary>
    public Guid? RecurringEntryId { get; private set; }
    /// <summary>The CSV import this came from, if it did.</summary>
    public Guid? ImportId { get; private set; }
    public IReadOnlyList<JournalLine> Lines => _lines;

    private JournalEntry() { } // EF Core creates objects through this.

    public static JournalEntry Create(
        Guid userId, DateOnly date, string description, IReadOnlyList<NewLine> lines, DateTimeOffset now,
        string? idempotencyKey = null)
    {
        description = Text.Clean(description, "A description", MaxDescriptionLength);
        if (lines.Count is < 2 or > MaxLines)
            throw new LedgerRuleException($"An entry needs 2-{MaxLines} lines.");

        foreach (var line in lines)
        {
            // Direction comes from Side, so a negative amount is always a mistake.
            if (line.Amount is <= 0 or > MaxAmount)
                throw new LedgerRuleException($"Every amount must be more than 0 and at most {Format(MaxAmount)}.");
            // Reject 10.005 instead of rounding it: a ledger must never change an amount silently.
            if (decimal.Round(line.Amount, 2) != line.Amount)
                throw new LedgerRuleException("Amounts can have at most 2 decimal places.");
        }

        var debits = lines.Where(l => l.Side == EntrySide.Debit).Sum(l => l.Amount);
        var credits = lines.Where(l => l.Side == EntrySide.Credit).Sum(l => l.Amount);
        if (debits != credits)
            throw new LedgerRuleException(
                $"Debits must equal credits. Debits are {Format(debits)} and credits are {Format(credits)}.");

        var entry = new JournalEntry
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Date = date,
            Description = description,
            CreatedAt = now,
            IdempotencyKey = idempotencyKey,
        };
        for (var i = 0; i < lines.Count; i++)
            entry._lines.Add(new JournalLine(entry.Id, i + 1, lines[i]));
        return entry;
    }

    /// <summary>The common two-line entry: one amount, debited to one account and credited to another.</summary>
    public static JournalEntry Transfer(
        Guid userId, DateOnly date, string description, Guid debitAccountId, Guid creditAccountId, decimal amount,
        DateTimeOffset now, Guid? recurringEntryId = null, Guid? importId = null)
    {
        if (debitAccountId == creditAccountId)
            throw new LedgerRuleException("The debit and credit accounts must be different.");
        var entry = Create(
            userId, date, description,
            [new(debitAccountId, EntrySide.Debit, amount), new(creditAccountId, EntrySide.Credit, amount)], now);
        entry.RecurringEntryId = recurringEntryId;
        entry.ImportId = importId;
        return entry;
    }

    /// <summary>
    /// The mirror image of this entry: every debit becomes a credit and the other
    /// way round, so together they add up to nothing.
    /// </summary>
    /// <param name="date">
    /// Defaults to today, not the original's date, so reports for past periods don't change.
    /// </param>
    public JournalEntry CreateReversal(DateOnly? date, string? description, DateTimeOffset now)
    {
        if (ReversesEntryId is not null)
            throw new LedgerRuleException("A reversal can't be reversed. Post the original entry again instead.");

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var reversalDate = date ?? (today > Date ? today : Date);
        if (reversalDate < Date)
            throw new LedgerRuleException($"A reversal can't be dated before the entry it reverses ({Date:yyyy-MM-dd}).");

        if (description is null)
        {
            description = $"Reversal of: {Description}";
            if (description.Length > MaxDescriptionLength)
            {
                // An emoji is two chars. Don't cut one in half: that isn't valid text.
                var end = char.IsHighSurrogate(description[MaxDescriptionLength - 1])
                    ? MaxDescriptionLength - 1 : MaxDescriptionLength;
                description = description[..end];
            }
        }

        var mirrored = Lines.OrderBy(l => l.LineNumber).Select(l => new NewLine(
            l.AccountId, l.Side == EntrySide.Debit ? EntrySide.Credit : EntrySide.Debit, l.Amount));
        var reversal = Create(UserId, reversalDate, description, [.. mirrored], now);
        reversal.ReversesEntryId = Id;
        return reversal;
    }

    /// <summary>Whether two entries say the same thing, ignoring their ids and when they were recorded.</summary>
    public bool HasSameContentAs(JournalEntry other) =>
        Date == other.Date
        && Description == other.Description
        && Lines.OrderBy(l => l.LineNumber).Select(l => (l.AccountId, l.Side, l.Amount))
            .SequenceEqual(other.Lines.OrderBy(l => l.LineNumber).Select(l => (l.AccountId, l.Side, l.Amount)));

    private static string Format(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}

/// <summary>One side of an entry: this much, to this account.</summary>
public class JournalLine
{
    public Guid JournalEntryId { get; private set; }
    /// <summary>1, 2, 3… so lines come back in the order they were sent.</summary>
    public int LineNumber { get; private set; }
    public Guid AccountId { get; private set; }
    public EntrySide Side { get; private set; }
    public decimal Amount { get; private set; }

    private JournalLine() { } // EF Core creates objects through this.

    internal JournalLine(Guid entryId, int lineNumber, NewLine line)
    {
        JournalEntryId = entryId;
        LineNumber = lineNumber;
        AccountId = line.AccountId;
        Side = line.Side;
        Amount = line.Amount;
    }
}
