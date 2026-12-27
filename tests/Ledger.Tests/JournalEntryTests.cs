using Ledger.Api.Data;
using Ledger.Api.Domain;

namespace Ledger.Tests;

/// <summary>The accounting rules on their own: no database, no HTTP.</summary>
public class JournalEntryTests
{
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateOnly Date = new(2026, 1, 15);
    private static readonly Guid Checking = Guid.NewGuid();
    private static readonly Guid Rent = Guid.NewGuid();
    private static readonly Guid Utilities = Guid.NewGuid();

    private static NewLine Debit(Guid account, decimal amount) => new(account, EntrySide.Debit, amount);
    private static NewLine Credit(Guid account, decimal amount) => new(account, EntrySide.Credit, amount);

    private static JournalEntry Create(params NewLine[] lines) =>
        JournalEntry.Create(User, Date, "Test", lines, DateTimeOffset.UnixEpoch);

    [Fact]
    public void Balanced_entry_is_created_with_its_lines_in_order()
    {
        var entry = Create(Debit(Rent, 1200m), Debit(Utilities, 80.55m), Credit(Checking, 1280.55m));

        Assert.Equal([Rent, Utilities, Checking], entry.Lines.Select(l => l.AccountId));
        Assert.Equal([1, 2, 3], entry.Lines.Select(l => l.LineNumber));
    }

    [Fact]
    public void Debits_must_equal_credits()
    {
        var error = Assert.Throws<LedgerRuleException>(() => Create(Debit(Rent, 100m), Credit(Checking, 99.99m)));
        Assert.Equal("Debits must equal credits. Debits are 100.00 and credits are 99.99.", error.Message);
    }

    [Fact]
    public void Two_debits_do_not_balance_even_when_the_amounts_match() =>
        Assert.Throws<LedgerRuleException>(() => Create(Debit(Rent, 100m), Debit(Checking, 100m)));

    [Fact]
    public void Cents_add_up_exactly() // With double, 0.1 + 0.2 != 0.3 and this would be rejected.
        => Create(Debit(Rent, 0.10m), Debit(Utilities, 0.20m), Credit(Checking, 0.30m));

    [Fact]
    public void An_entry_needs_at_least_two_lines()
    {
        Assert.Throws<LedgerRuleException>(() => Create());
        Assert.Throws<LedgerRuleException>(() => Create(Debit(Rent, 100m)));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-50")]              // balanced, but a negative debit is really a credit
    [InlineData("10.005")]           // half a cent
    [InlineData("1000000000000.00")] // one cent over the limit
    public void Bad_amounts_are_rejected(string amount)
    {
        var value = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Throws<LedgerRuleException>(() => Create(Debit(Rent, value), Credit(Checking, value)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("two\nlines")]
    [InlineData("nul\0")]
    public void Bad_descriptions_are_rejected(string description) =>
        Assert.Throws<LedgerRuleException>(() => JournalEntry.Create(
            User, Date, description, [Debit(Rent, 1m), Credit(Checking, 1m)], DateTimeOffset.UnixEpoch));

    [Theory]
    [InlineData(AccountType.Asset, EntrySide.Debit)]
    [InlineData(AccountType.Expense, EntrySide.Debit)]
    [InlineData(AccountType.Liability, EntrySide.Credit)]
    [InlineData(AccountType.Equity, EntrySide.Credit)]
    [InlineData(AccountType.Income, EntrySide.Credit)]
    public void Each_account_type_has_its_normal_side(AccountType type, EntrySide expected) =>
        Assert.Equal(expected, type.NormalSide());

    [Fact]
    public void Clock_never_gives_a_digit_PostgreSQL_would_drop()
    {
        var clock = new DatabaseClock();
        Assert.All(Enumerable.Range(0, 1000), _ => Assert.Equal(0, clock.GetUtcNow().Ticks % 10));
    }

    [Fact]
    public void Reversal_defaults_to_today_but_never_before_the_original()
    {
        var now = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        JournalEntry On(DateOnly date) =>
            JournalEntry.Create(User, date, "x", [Debit(Rent, 1m), Credit(Checking, 1m)], now);

        Assert.Equal(new(2026, 3, 1), On(new(2026, 1, 1)).CreateReversal(null, null, now).Date);
        Assert.Equal(new(2026, 4, 1), On(new(2026, 4, 1)).CreateReversal(null, null, now).Date);
    }

    [Fact]
    public void Long_description_is_shortened_for_the_reversal_without_splitting_an_emoji()
    {
        // "Reversal of: " is 13 characters, so the 200th falls in the middle of the emoji.
        var description = new string('a', 186) + "\U0001F600";
        var entry = JournalEntry.Create(
            User, Date, description, [Debit(Rent, 1m), Credit(Checking, 1m)], DateTimeOffset.UnixEpoch);

        var reversal = entry.CreateReversal(null, null, DateTimeOffset.UnixEpoch);
        Assert.Equal("Reversal of: " + new string('a', 186), reversal.Description);
    }
}
