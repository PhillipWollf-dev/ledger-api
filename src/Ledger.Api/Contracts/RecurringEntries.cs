using Ledger.Api.Domain;

namespace Ledger.Api.Contracts;

public record CreateRecurringEntryRequest
{
    public required string Description { get; init; }
    public required Guid DebitAccountId { get; init; }
    public required Guid CreditAccountId { get; init; }
    public required decimal Amount { get; init; }
    public required Frequency Frequency { get; init; }
    /// <summary>The first date to post for. Dates already past are posted within a few minutes.</summary>
    public required DateOnly StartDate { get; init; }
    /// <summary>Leave out for no end.</summary>
    public DateOnly? EndDate { get; init; }
}

/// <param name="NextDate">Null when the schedule has ended or was stopped.</param>
public record RecurringEntryResponse(
    Guid Id, string Description, Guid DebitAccountId, Guid CreditAccountId, decimal Amount,
    Frequency Frequency, DateOnly StartDate, DateOnly? EndDate, int PostedCount, DateOnly? NextDate,
    DateTimeOffset? StoppedAt, DateTimeOffset CreatedAt)
{
    public static RecurringEntryResponse From(RecurringEntry r) => new(
        r.Id, r.Description, r.DebitAccountId, r.CreditAccountId, r.Amount, r.Frequency, r.StartDate, r.EndDate,
        r.PostedCount, r.NextDate, r.StoppedAt, r.CreatedAt);
}
