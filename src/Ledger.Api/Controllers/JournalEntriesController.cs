using System.ComponentModel.DataAnnotations;
using Ledger.Api.Contracts;
using Ledger.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Api.Controllers;

/// <summary>There is deliberately no PUT or DELETE: posted entries never change.</summary>
[ApiController]
[Route("api/journal-entries")]
[Produces("application/json")]
public class JournalEntriesController(JournalService journal) : ControllerBase
{
    [HttpPost]
    [EndpointSummary("Post an entry. Its debits must equal its credits")]
    [ProducesResponseType<JournalEntryResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<JournalEntryResponse>> Post(PostJournalEntryRequest request, CancellationToken ct)
    {
        var entry = await journal.PostAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = entry.Id }, JournalEntryResponse.From(entry));
    }

    [HttpGet("{id:guid}")]
    [EndpointSummary("Get one entry")]
    [ProducesResponseType<JournalEntryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<JournalEntryResponse>> Get(Guid id, CancellationToken ct) =>
        await journal.FindAsync(id, ct) is { } entry ? JournalEntryResponse.From(entry) : NotFound();

    [HttpGet]
    [EndpointSummary("List entries, newest first")]
    public Task<JournalEntryPage> List(
        DateOnly? from, DateOnly? to, Guid? accountId,
        [Range(1, 1_000_000)] int page = 1, [Range(1, 100)] int pageSize = 50, CancellationToken ct = default) =>
        journal.ListAsync(from, to, accountId, page, pageSize, ct);
}
