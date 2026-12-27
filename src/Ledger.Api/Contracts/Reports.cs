namespace Ledger.Api.Contracts;

/// <summary>Accounts whose amount is zero are left out of every report.</summary>
public record ReportLine(Guid AccountId, string Code, string Name, decimal Amount);

public record ReportSection(decimal Total, IReadOnlyList<ReportLine> Accounts);

/// <summary>One of the two is always 0.</summary>
public record TrialBalanceLine(Guid AccountId, string Code, string Name, decimal Debit, decimal Credit);

/// <summary>The two totals are always equal. If they weren't, the books would be broken.</summary>
public record TrialBalanceResponse(
    DateOnly AsOf, decimal TotalDebits, decimal TotalCredits, IReadOnlyList<TrialBalanceLine> Accounts);

/// <param name="NetIncome">Income minus expenses. Negative is a loss.</param>
public record IncomeStatementResponse(
    DateOnly From, DateOnly To, ReportSection Income, ReportSection Expenses, decimal NetIncome);

/// <param name="Equity">The equity accounts, without the earnings below.</param>
/// <param name="RetainedEarnings">All income minus all expenses since the books began.</param>
/// <param name="TotalLiabilitiesAndEquity">Liabilities + equity + retained earnings. Always equals total assets.</param>
public record BalanceSheetResponse(
    DateOnly AsOf, ReportSection Assets, ReportSection Liabilities, ReportSection Equity,
    decimal RetainedEarnings, decimal TotalLiabilitiesAndEquity);
