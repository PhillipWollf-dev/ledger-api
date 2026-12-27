using Ledger.Api.Contracts;
using Ledger.Api.Domain;

namespace Ledger.Api.Services;

/// <summary>
/// The three standard reports. None of them stores anything: each is the same
/// account totals, arranged to answer a different question.
/// </summary>
public class ReportService(AccountService accounts)
{
    /// <summary>Do the books add up? Every account's balance, in a debit or a credit column.</summary>
    public async Task<TrialBalanceResponse> GetTrialBalanceAsync(DateOnly? asOf, CancellationToken ct)
    {
        var balances = await accounts.GetBalancesAsync(asOf, accountId: null, ct);
        List<TrialBalanceLine> lines = [.. balances.Accounts
            .Select(a => (Account: a, Net: a.TotalDebits - a.TotalCredits))
            .Where(a => a.Net != 0)
            .Select(a => new TrialBalanceLine(
                a.Account.AccountId, a.Account.Code, a.Account.Name,
                Debit: Math.Max(a.Net, 0), Credit: Math.Max(-a.Net, 0)))];
        return new TrialBalanceResponse(balances.AsOf, lines.Sum(l => l.Debit), lines.Sum(l => l.Credit), lines);
    }

    /// <summary>What came in and went out over a period? Both dates are included.</summary>
    public async Task<IncomeStatementResponse> GetIncomeStatementAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (from > to) throw new LedgerRuleException("The from date can't be after the to date.");
        var totals = await accounts.GetTotalsAsync(from, to, accountId: null, ct);
        var income = Section(totals, AccountType.Income);
        var expenses = Section(totals, AccountType.Expense);
        return new IncomeStatementResponse(from, to, income, expenses, income.Total - expenses.Total);
    }

    /// <summary>What do you own and owe at the end of a day?</summary>
    public async Task<BalanceSheetResponse> GetBalanceSheetAsync(DateOnly? asOf, CancellationToken ct)
    {
        var balances = await accounts.GetBalancesAsync(asOf, accountId: null, ct);
        var assets = Section(balances.Accounts, AccountType.Asset);
        var liabilities = Section(balances.Accounts, AccountType.Liability);
        var equity = Section(balances.Accounts, AccountType.Equity);

        // Paper ledgers move profit into an equity account with "closing entries" each
        // year. Here it's worked out on the spot, so there's no year-end step to forget.
        var retainedEarnings =
            Section(balances.Accounts, AccountType.Income).Total
            - Section(balances.Accounts, AccountType.Expense).Total;

        return new BalanceSheetResponse(
            balances.AsOf, assets, liabilities, equity, retainedEarnings,
            liabilities.Total + equity.Total + retainedEarnings);
    }

    private static ReportSection Section(IReadOnlyList<AccountBalanceResponse> balances, AccountType type)
    {
        List<ReportLine> lines = [.. balances
            .Where(b => b.Type == type && b.Balance != 0)
            .Select(b => new ReportLine(b.AccountId, b.Code, b.Name, b.Balance))];
        return new ReportSection(lines.Sum(l => l.Amount), lines);
    }
}
