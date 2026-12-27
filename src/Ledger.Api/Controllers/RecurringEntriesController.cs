using System.ComponentModel.DataAnnotations;
using Ledger.Api.Contracts;
using Ledger.Api.Domain;
using Ledger.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Api.Controllers;

[ApiController]
[Route("api/recurring-entries")]
[Produces("application/json")]
public class RecurringEntriesController(RecurringEntryService recurring) : ControllerBase
{
    [HttpPost]
    [EndpointSummary("Schedule an entry to be posted every week, month or year")]
    [ProducesResponseType<RecurringEntryResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<RecurringEntryResponse>> Create(
        CreateRecurringEntryRequest request,
        [FromHeader(Name = "Idempotency-Key"), Required, MaxLength(JournalEntry.MaxIdempotencyKeyLength)]
        string idempotencyKey,
        CancellationToken ct)
    {
        var (schedule, replayed) = await recurring.CreateAsync(request, idempotencyKey, ct);
        if (replayed) Response.Headers["Idempotency-Replayed"] = "true";
        return CreatedAtAction(nameof(Get), new { id = schedule.Id }, RecurringEntryResponse.From(schedule));
    }

    [HttpGet]
    [EndpointSummary("List schedules, including ended ones")]
    public async Task<IEnumerable<RecurringEntryResponse>> List(CancellationToken ct) =>
        (await recurring.ListAsync(ct)).Select(RecurringEntryResponse.From);

    [HttpGet("{id:guid}")]
    [EndpointSummary("Get one schedule")]
    [ProducesResponseType<RecurringEntryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RecurringEntryResponse>> Get(Guid id, CancellationToken ct) =>
        await recurring.FindAsync(id, ct) is { } schedule ? RecurringEntryResponse.From(schedule) : NotFound();

    [HttpPost("{id:guid}/stop")]
    [EndpointSummary("Stop a schedule. Entries already posted stay")]
    [ProducesResponseType<RecurringEntryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RecurringEntryResponse>> Stop(Guid id, CancellationToken ct) =>
        await recurring.StopAsync(id, ct) is { } schedule ? RecurringEntryResponse.From(schedule) : NotFound();
}
