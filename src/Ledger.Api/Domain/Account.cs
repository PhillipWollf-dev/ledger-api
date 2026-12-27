namespace Ledger.Api.Domain;

public enum AccountType { Asset, Liability, Equity, Income, Expense }

public enum EntrySide { Debit, Credit }

public static class AccountTypeExtensions
{
    /// <summary>
    /// The side that makes an account of this type grow. Assets and expenses
    /// grow with debits; liabilities, equity and income grow with credits.
    /// </summary>
    public static EntrySide NormalSide(this AccountType type) => type switch
    {
        AccountType.Asset or AccountType.Expense => EntrySide.Debit,
        AccountType.Liability or AccountType.Equity or AccountType.Income => EntrySide.Credit,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown account type."),
    };
}

/// <summary>One bucket money moves in or out of, e.g. "1000 Checking".</summary>
public class Account
{
    public const int MaxCodeLength = 20;
    public const int MaxNameLength = 100;

    public Guid Id { get; private set; }
    /// <summary>Whose books this account is in.</summary>
    public Guid UserId { get; private set; }
    public string Code { get; private set; } = null!;
    public string Name { get; private set; } = null!;
    public AccountType Type { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private Account() { } // EF Core creates objects through this.

    public static Account Create(
        Guid userId, string code, string name, AccountType type, DateTimeOffset now)
    {
        return new Account
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Code = Text.Clean(code, "An account code", MaxCodeLength),
            Name = Text.Clean(name, "An account name", MaxNameLength),
            Type = type,
            CreatedAt = now,
        };
    }
}
