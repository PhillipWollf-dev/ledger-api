using Ledger.Api.Contracts;
using Ledger.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Ledger.Api.Controllers;

[ApiController]
[Route("api/reports")]
[Produces("application/json")]
public class ReportsController(ReportService reports) : ControllerBase
{
    [HttpGet("trial-balance")]
    [EndpointSummary("Do the books add up? Every balance in a debit or credit column (default: today, UTC)")]
    public Task<TrialBalanceResponse> TrialBalance(DateOnly? asOf, CancellationToken ct) =>
        reports.GetTrialBalanceAsync(asOf, ct);

    [HttpGet("income-statement")]
    [EndpointSummary("Income, expenses and what was left, from one day to another (both included)")]
    [ProducesResponseType<IncomeStatementResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<IncomeStatementResponse> IncomeStatement(
        [BindRequired] DateOnly from, [BindRequired] DateOnly to, CancellationToken ct) =>
        reports.GetIncomeStatementAsync(from, to, ct);

    [HttpGet("balance-sheet")]
    [EndpointSummary("What you own and owe at the end of a day (default: today, UTC)")]
    public Task<BalanceSheetResponse> BalanceSheet(DateOnly? asOf, CancellationToken ct) =>
        reports.GetBalanceSheetAsync(asOf, ct);
}
