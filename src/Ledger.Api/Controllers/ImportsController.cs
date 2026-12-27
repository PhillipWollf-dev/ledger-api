using Ledger.Api.Contracts;
using Ledger.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Api.Controllers;

[ApiController]
[Route("api/imports")]
[Produces("application/json")]
public class ImportsController(ImportService imports) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(2 * ImportService.MaxFileBytes)] // stops reading a huge upload early
    [EndpointSummary("Import entries from a CSV file: all of them, or none if any row is wrong")]
    [EndpointDescription(
        "Columns: date (2026-01-31), description, debit and credit (account codes), amount (1200.50). " +
        "Uploading the same file again returns the first import and posts nothing.")]
    [ProducesResponseType<ImportResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ImportResponse>> Create(IFormFile file, CancellationToken ct)
    {
        if (file.Length > ImportService.MaxFileBytes)
            return Problem(
                statusCode: StatusCodes.Status413PayloadTooLarge,
                detail: $"A file can be at most {ImportService.MaxFileBytes / 1_000_000} MB.");

        using var content = new MemoryStream();
        await file.CopyToAsync(content, ct);
        var (import, replayed) = await imports.ImportAsync(content.ToArray(), ct);
        if (replayed) Response.Headers["Idempotency-Replayed"] = "true";
        return StatusCode(StatusCodes.Status201Created, ImportResponse.From(import));
    }
}
