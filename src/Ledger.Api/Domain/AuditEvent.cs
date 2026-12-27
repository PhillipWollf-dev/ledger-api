namespace Ledger.Api.Domain;

public enum AuditAction
{
    AccountCreated, AccountUpdated, EntryPosted, EntryReversed, RecurringCreated, RecurringStopped,
}

/// <summary>
/// One line of history: who did what, and when. Written by LedgerDbContext in the
/// same transaction as the change itself, so there's never one without the other.
/// </summary>
public class AuditEvent
{
    public long Id { get; private set; }
    public Guid UserId { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
    public AuditAction Action { get; private set; }
    /// <summary>The account, entry or schedule it happened to.</summary>
    public Guid EntityId { get; private set; }
    /// <summary>For updates, JSON like {"Name":{"from":"Old","to":"New"}}. Otherwise null.</summary>
    public string? Changes { get; private set; }

    private AuditEvent() { } // EF Core creates objects through this.

    public AuditEvent(Guid userId, DateTimeOffset occurredAt, AuditAction action, Guid entityId, string? changes)
    {
        UserId = userId;
        OccurredAt = occurredAt;
        Action = action;
        EntityId = entityId;
        Changes = changes;
    }
}
