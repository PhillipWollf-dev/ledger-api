using Ledger.Api.Domain;

namespace Ledger.Api.Contracts;

public record PostJournalEntryRequest
{
    public required DateOnly Date { get; init; }
    public required string Description { get; init; }
    public required IReadOnlyList<PostJournalLineRequest> Lines { get; init; }
}

// A struct can't be null, so "lines": [null] is refused with 400 like any other bad JSON.
public readonly record struct PostJournalLineRequest
{
    public required Guid AccountId { get; init; }
    public required EntrySide Side { get; init; }
    public required decimal Amount { get; init; }
}

public record ReverseJournalEntryRequest
{
    /// <summary>Defaults to today (UTC).</summary>
    public DateOnly? Date { get; init; }
    /// <summary>Defaults to "Reversal of: " and the original description.</summary>
    public string? Description { get; init; }
}

public record JournalLineResponse(Guid AccountId, EntrySide Side, decimal Amount);

public record JournalEntryResponse(
    Guid Id, DateOnly Date, string Description, DateTimeOffset CreatedAt,
    Guid? ReversesEntryId, Guid? ReversedByEntryId, Guid? RecurringEntryId, Guid? ImportId,
    IReadOnlyList<JournalLineResponse> Lines)
{
    public static JournalEntryResponse From(JournalEntry e) => new(
        e.Id, e.Date, e.Description, e.CreatedAt, e.ReversesEntryId, e.ReversedBy?.Id, e.RecurringEntryId, e.ImportId,
        [.. e.Lines.OrderBy(l => l.LineNumber).Select(l => new JournalLineResponse(l.AccountId, l.Side, l.Amount))]);
}

public record JournalEntryPage(int Page, int PageSize, int TotalCount, IReadOnlyList<JournalEntryResponse> Items);
