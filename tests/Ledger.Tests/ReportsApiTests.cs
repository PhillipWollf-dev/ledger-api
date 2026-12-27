using System.Net;
using System.Net.Http.Json;
using System.Text;
using Ledger.Api.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Tests;

public class ReportsApiTests(LedgerApi api) : ApiTest(api)
{
    /// <summary>The same two months as docs/stage-5-guide.md, worked out by hand there.</summary>
    private const string TwoMonths = """
        date,description,debit,credit,amount
        2026-01-01,Opening balance,1000,3000,2000
        2026-01-05,January rent,5000,1000,1200
        2026-01-10,Groceries on the card,5100,2000,150.25
        2026-01-20,Laptop on the card,1500,2000,900
        2026-01-31,January salary,1000,4000,3000
        2026-02-03,Pay off some of the card,2000,1000,500
        2026-02-05,February rent,5000,1000,1200
        2026-02-12,Grocery refund,2000,5100,20.25
        """;

    private static readonly (string Code, string Name, string Type)[] Chart =
    [
        ("1000", "Checking", "Asset"), ("1500", "Laptop", "Asset"), ("2000", "Credit card", "Liability"),
        ("3000", "Opening balances", "Equity"), ("4000", "Salary", "Income"),
        ("5000", "Rent", "Expense"), ("5100", "Groceries", "Expense"), ("9999", "Never used", "Asset"),
    ];

    private async Task SetUpBooks(string csv)
    {
        foreach (var (code, name, type) in Chart)
            await Read<AccountResponse>(
                await Client.PostAsJsonAsync("/api/accounts", new { code, name, type }), HttpStatusCode.Created);
        await Read<ImportResponse>(
            await Client.PostAsync("/api/imports",
                new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "books.csv" } }),
            HttpStatusCode.Created);
    }

    private async Task<T> Report<T>(string url) =>
        await Read<T>(await Client.GetAsync($"/api/reports/{url}"), HttpStatusCode.OK);

    private static IEnumerable<(string, decimal)> Lines(ReportSection section) =>
        section.Accounts.Select(a => (a.Name, a.Amount));

    [Fact]
    public async Task Trial_balance()
    {
        await SetUpBooks(TwoMonths);
        var report = await Report<TrialBalanceResponse>("trial-balance?asOf=2026-02-28");
        Assert.Equal(
            [
                ("Checking", 2100m, 0m), ("Laptop", 900m, 0m), ("Credit card", 0m, 530m),
                ("Opening balances", 0m, 2000m), ("Salary", 0m, 3000m), ("Rent", 2400m, 0m), ("Groceries", 130m, 0m),
            ],
            report.Accounts.Select(a => (a.Name, a.Debit, a.Credit)));
        Assert.Equal((5530m, 5530m), (report.TotalDebits, report.TotalCredits));
    }

    [Fact]
    public async Task Income_statement_covers_only_its_period()
    {
        await SetUpBooks(TwoMonths);

        // Both ends count: the opening day and the salary on the 31st.
        var january = await Report<IncomeStatementResponse>("income-statement?from=2026-01-01&to=2026-01-31");
        Assert.Equal([("Salary", 3000m)], Lines(january.Income));
        Assert.Equal([("Rent", 1200m), ("Groceries", 150.25m)], Lines(january.Expenses));
        Assert.Equal((3000m, 1350.25m, 1649.75m), (january.Income.Total, january.Expenses.Total, january.NetIncome));

        // No salary, and a refund bigger than what was spent on groceries: both are allowed.
        var february = await Report<IncomeStatementResponse>("income-statement?from=2026-02-01&to=2026-02-28");
        Assert.Empty(february.Income.Accounts);
        Assert.Equal([("Rent", 1200m), ("Groceries", -20.25m)], Lines(february.Expenses));
        Assert.Equal(-1179.75m, february.NetIncome);

        var oneDay = await Report<IncomeStatementResponse>("income-statement?from=2026-01-05&to=2026-01-05");
        Assert.Equal(-1200m, oneDay.NetIncome);
    }

    [Fact]
    public async Task Balance_sheet()
    {
        await SetUpBooks(TwoMonths);

        var january = await Report<BalanceSheetResponse>("balance-sheet?asOf=2026-01-31");
        Assert.Equal([("Checking", 3800m), ("Laptop", 900m)], Lines(january.Assets));
        Assert.Equal([("Credit card", 1050.25m)], Lines(january.Liabilities));
        Assert.Equal([("Opening balances", 2000m)], Lines(january.Equity));
        Assert.Equal(1649.75m, january.RetainedEarnings);
        Assert.Equal((4700m, 4700m), (january.Assets.Total, january.TotalLiabilitiesAndEquity));

        var february = await Report<BalanceSheetResponse>("balance-sheet?asOf=2026-02-28");
        Assert.Equal(470m, february.RetainedEarnings);
        Assert.Equal((3000m, 3000m), (february.Assets.Total, february.TotalLiabilitiesAndEquity));
    }

    [Fact]
    public async Task Reports_always_agree_with_each_other()
    {
        // 400 random entries between random accounts. No numbers are worked out by hand
        // here: these rules must hold for any books at all.
        var random = new Random(12345);
        var codes = Chart.Select(c => c.Code).SkipLast(1).ToArray();
        var csv = new StringBuilder("date,description,debit,credit,amount\n");
        for (var i = 0; i < 400; i++)
        {
            var pair = random.GetItems(codes, 2);
            if (pair[0] == pair[1]) continue;
            var date = new DateOnly(2026, 1, 1).AddDays(random.Next(365));
            csv.Append($"{date:yyyy-MM-dd},Random,{pair[0]},{pair[1]},{random.Next(1, 1_000_000)}.{random.Next(10, 100)}\n");
        }
        await SetUpBooks(csv.ToString());

        var earningsBefore = 0m;
        for (var month = 1; month <= 12; month++)
        {
            var from = new DateOnly(2026, month, 1);
            var to = from.AddMonths(1).AddDays(-1);
            var trial = await Report<TrialBalanceResponse>($"trial-balance?asOf={to:yyyy-MM-dd}");
            var sheet = await Report<BalanceSheetResponse>($"balance-sheet?asOf={to:yyyy-MM-dd}");
            var income = await Report<IncomeStatementResponse>($"income-statement?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");

            Assert.NotEqual(0, trial.TotalDebits);
            Assert.Equal(trial.TotalDebits, trial.TotalCredits);
            Assert.Equal(sheet.Assets.Total, sheet.TotalLiabilitiesAndEquity);
            // What you earned this month is how much your earnings grew.
            Assert.Equal(sheet.RetainedEarnings - earningsBefore, income.NetIncome);
            earningsBefore = sheet.RetainedEarnings;
        }
    }

    [Fact]
    public async Task Books_with_no_entries_give_empty_reports()
    {
        var trial = await Report<TrialBalanceResponse>("trial-balance");
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow), trial.AsOf);
        Assert.Empty(trial.Accounts);
        Assert.Equal(0m, (await Report<BalanceSheetResponse>("balance-sheet")).TotalLiabilitiesAndEquity);
    }

    [Theory]
    [InlineData("income-statement", HttpStatusCode.BadRequest)]
    [InlineData("income-statement?from=2026-01-01", HttpStatusCode.BadRequest)]
    [InlineData("income-statement?from=2026-02-30&to=2026-03-01", HttpStatusCode.BadRequest)]
    [InlineData("income-statement?from=2026-02-01&to=2026-01-31", HttpStatusCode.UnprocessableEntity)]
    [InlineData("balance-sheet?asOf=yesterday", HttpStatusCode.BadRequest)]
    public async Task Bad_dates_are_refused(string url, HttpStatusCode expected) =>
        await Read<ProblemDetails>(await Client.GetAsync($"/api/reports/{url}"), expected);
}
