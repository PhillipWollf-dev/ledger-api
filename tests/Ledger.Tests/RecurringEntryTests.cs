using Ledger.Api.Domain;

namespace Ledger.Tests;

/// <summary>The date rules, without a database.</summary>
public class RecurringEntryTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Rent = Guid.NewGuid(), Checking = Guid.NewGuid();

    private static RecurringEntry Schedule(
        Frequency frequency, DateOnly start, DateOnly? end = null, decimal amount = 1200m, Guid? credit = null) =>
        RecurringEntry.Create(
            Guid.NewGuid(), "Rent", Rent, credit ?? Checking, amount, frequency, start, end, Now, "key");

    private static List<string> Dates(RecurringEntry schedule, int max)
    {
        var dates = new List<string>();
        while (schedule.NextDate is not null && dates.Count < max)
            dates.Add(schedule.MakeNextEntry(Now).Date.ToString("yyyy-MM-dd"));
        return dates;
    }

    [Fact]
    public void Monthly_on_the_31st_uses_the_last_day_of_short_months_and_then_goes_back() =>
        Assert.Equal(
            ["2026-01-31", "2026-02-28", "2026-03-31", "2026-04-30", "2026-05-31"],
            Dates(Schedule(Frequency.Monthly, new(2026, 1, 31)), 5));

    [Fact]
    public void Weekly_and_yearly_dates()
    {
        Assert.Equal(["2026-02-25", "2026-03-04"], Dates(Schedule(Frequency.Weekly, new(2026, 2, 25)), 2));
        Assert.Equal(
            ["2028-02-29", "2029-02-28", "2030-02-28", "2031-02-28", "2032-02-29"],
            Dates(Schedule(Frequency.Yearly, new(2028, 2, 29)), 5));
    }

    [Theory]
    [InlineData(1, 1)]  // the last day is included
    [InlineData(2, 1)]
    [InlineData(28, 1)]
    public void Ends_after_the_last_date_in_range(int endDay, int startDay)
    {
        var schedule = Schedule(Frequency.Monthly, new(2026, 2, startDay), new(2026, 4, endDay));
        Assert.Equal(["2026-02-01", "2026-03-01", "2026-04-01"], Dates(schedule, 100));
        Assert.Null(schedule.NextDate);
        Assert.Equal(3, schedule.PostedCount);
    }

    [Fact]
    public void Refuses_a_schedule_that_could_never_post()
    {
        Assert.Throws<LedgerRuleException>(() => Schedule(Frequency.Weekly, new(2025, 1, 14)));
        Assert.Throws<LedgerRuleException>(() => Schedule(Frequency.Weekly, new(2036, 1, 16)));
        Assert.Throws<LedgerRuleException>(() => Schedule(Frequency.Weekly, new(2026, 2, 2), new(2026, 2, 1)));
        Assert.Throws<LedgerRuleException>(() => Schedule(Frequency.Weekly, new(2026, 2, 2), amount: 0));
        Assert.Throws<LedgerRuleException>(() => Schedule(Frequency.Weekly, new(2026, 2, 2), amount: 1.005m));
        Assert.Throws<LedgerRuleException>(() => Schedule(Frequency.Weekly, new(2026, 2, 2), credit: Rent));
    }
}
