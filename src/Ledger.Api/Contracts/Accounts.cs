using Ledger.Api.Domain;

namespace Ledger.Api.Contracts;

// `required` makes the JSON reader reject a missing field with 400, rather
// than quietly using a default (a missing "type" would otherwise be Asset).

public record CreateAccountRequest
{
    public required string Code { get; init; }
    public required string Name { get; init; }
    public required AccountType Type { get; init; }
}

public record UpdateAccountRequest
{
    public required string Code { get; init; }
    public required string Name { get; init; }
    /// <summary>The version you last read. If the account has changed since, you get 409.</summary>
    public required uint Version { get; init; }
}

public record AccountResponse(
    Guid Id, string Code, string Name, AccountType Type, DateTimeOffset CreatedAt, uint Version)
{
    public static AccountResponse From(Account a) => new(a.Id, a.Code, a.Name, a.Type, a.CreatedAt, a.Version);
}

/// <param name="Balance">
/// Positive when the account is on its normal side: money you have in an
/// asset, money you owe on a liability. Negative means the opposite, such as
/// an overdrawn checking account.
/// </param>
public record AccountBalanceResponse(
    Guid AccountId, string Code, string Name, AccountType Type,
    decimal TotalDebits, decimal TotalCredits, decimal Balance);

public record BalancesResponse(DateOnly AsOf, IReadOnlyList<AccountBalanceResponse> Accounts);
