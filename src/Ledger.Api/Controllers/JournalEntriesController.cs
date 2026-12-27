using System.ComponentModel.DataAnnotations;
using Ledger.Api.Contracts;
using Ledger.Api.Domain;
using Ledger.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Api.Controllers;

/// <summary>There is deliberately no PUT or DELETE: posted entries never change, they're reversed.</summary>
[ApiController]
[Route("api/journal-entries")]
[Produces("application/json")]
public class JournalEntriesController(JournalService journal) : ControllerBase
{
    [HttpPost]
    [EndpointSummary("Post an entry. Its debits must equal its credits")]
    [EndpointDescription("Send a new Idempotency-Key (a GUID is ideal) for each new entry, and the same one when retrying.")]
    [ProducesResponseType<JournalEntryResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<JournalEntryResponse>> Post(
        PostJournalEntryRequest request,
        [FromHeader(Name = "Idempotency-Key"), Required, MaxLength(JournalEntry.MaxIdempotencyKeyLength)]
        string idempotencyKey,
        CancellationToken ct)
    {
        var (entry, replayed) = await journal.PostAsync(request, idempotencyKey, ct);
        // Same status and body as the first time, so a retry needs no special handling.
        if (replayed) Response.Headers["Idempotency-Replayed"] = "true";
        return CreatedAtAction(nameof(Get), new { id = entry.Id }, JournalEntryResponse.From(entry));
    }

    [HttpPost("{id:guid}/reverse")]
    [EndpointSummary("Cancel an entry by posting its mirror image")]
    [ProducesResponseType<JournalEntryResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<JournalEntryResponse>> Reverse(
        Guid id, ReverseJournalEntryRequest request, CancellationToken ct)
    {
        if (await journal.ReverseAsync(id, request, ct) is not { } result) return NotFound();
        if (result.Reversal is not { } reversal)
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                detail: $"This entry was already reversed by {result.AlreadyReversedBy}.");
        return CreatedAtAction(nameof(Get), new { id = reversal.Id }, JournalEntryResponse.From(reversal));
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
