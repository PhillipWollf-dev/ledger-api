using Ledger.Api.Contracts;
using Ledger.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Api.Controllers;

[ApiController]
[Route("api/accounts")]
[Produces("application/json")]
public class AccountsController(AccountService accounts) : ControllerBase
{
    [HttpPost]
    [EndpointSummary("Create an account")]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<AccountResponse>> Create(CreateAccountRequest request, CancellationToken ct)
    {
        var account = await accounts.CreateAsync(request, ct);
        if (account is null) return CodeTaken(request.Code);
        return CreatedAtAction(nameof(Get), new { id = account.Id }, AccountResponse.From(account));
    }

    [HttpGet]
    [EndpointSummary("List accounts, ordered by code")]
    public async Task<IReadOnlyList<AccountResponse>> List(CancellationToken ct) =>
        [.. (await accounts.ListAsync(ct)).Select(AccountResponse.From)];

    [HttpGet("{id:guid}")]
    [EndpointSummary("Get one account")]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AccountResponse>> Get(Guid id, CancellationToken ct) =>
        await accounts.FindAsync(id, ct) is { } account ? AccountResponse.From(account) : NotFound();

    [HttpPut("{id:guid}")]
    [EndpointSummary("Change an account's code or name")]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<AccountResponse>> Update(
        Guid id, UpdateAccountRequest request, CancellationToken ct)
    {
        var (result, account) = await accounts.UpdateAsync(id, request, ct);
        return result switch
        {
            AccountService.UpdateResult.Updated => AccountResponse.From(account!),
            AccountService.UpdateResult.CodeTaken => CodeTaken(request.Code),
            AccountService.UpdateResult.ChangedByAnother => Problem(
                statusCode: StatusCodes.Status409Conflict,
                detail: "This account changed since you read it. Get it again, then retry with its new version."),
            _ => NotFound(),
        };
    }

    private ObjectResult CodeTaken(string code) => Problem(
        statusCode: StatusCodes.Status409Conflict,
        detail: $"An account with code '{code.Trim()}' already exists.");

    [HttpGet("balances")]
    [EndpointSummary("Every account's balance at the end of a day (default: today, UTC)")]
    public Task<BalancesResponse> Balances(DateOnly? asOf, CancellationToken ct) =>
        accounts.GetBalancesAsync(asOf, accountId: null, ct);

    [HttpGet("{id:guid}/balance")]
    [EndpointSummary("One account's balance at the end of a day (default: today, UTC)")]
    [ProducesResponseType<AccountBalanceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AccountBalanceResponse>> Balance(Guid id, DateOnly? asOf, CancellationToken ct) =>
        (await accounts.GetBalancesAsync(asOf, id, ct)).Accounts.SingleOrDefault() is { } balance
            ? balance
            : NotFound();
}
