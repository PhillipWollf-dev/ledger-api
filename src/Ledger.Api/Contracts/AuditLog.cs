using System.Text.Json;
using Ledger.Api.Domain;

namespace Ledger.Api.Contracts;

/// <param name="Changes">For updates, each changed field with its old and new value.</param>
public record AuditEventResponse(
    long Id, DateTimeOffset OccurredAt, AuditAction Action, Guid EntityId, JsonElement? Changes)
{
    public static AuditEventResponse From(AuditEvent e) => new(
        e.Id, e.OccurredAt, e.Action, e.EntityId,
        e.Changes is null ? null : JsonSerializer.Deserialize<JsonElement>(e.Changes));
}

public record AuditLogPage(int Page, int PageSize, int TotalCount, IReadOnlyList<AuditEventResponse> Items);
