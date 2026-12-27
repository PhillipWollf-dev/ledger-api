using System.ComponentModel.DataAnnotations;
using Ledger.Api.Contracts;
using Ledger.Api.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Controllers;

/// <summary>Read-only: events are written by LedgerDbContext, never by a caller.</summary>
[ApiController]
[Route("api/audit-log")]
[Produces("application/json")]
public class AuditLogController(LedgerDbContext db) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Every change to your books, newest first")]
    public async Task<AuditLogPage> List(
        Guid? entityId,
        [Range(1, 1_000_000)] int page = 1, [Range(1, 100)] int pageSize = 50, CancellationToken ct = default)
    {
        var query = db.AuditEvents.AsNoTracking().Where(e => entityId == null || e.EntityId == entityId);
        var total = await query.CountAsync(ct);
        var events = await query
            .OrderByDescending(e => e.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new AuditLogPage(page, pageSize, total, [.. events.Select(AuditEventResponse.From)]);
    }
}
