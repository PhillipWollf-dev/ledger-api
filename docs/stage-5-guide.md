# Stage 5 guide: reports

There's no database change this time, so upgrading only means running the new code.

## Three reports, three questions

| Report | Question | Covers |
| --- | --- | --- |
| Trial balance | Do the books add up? | Every account, up to one day |
| Income statement | How did this period go? | Income and expenses, between two days |
| Balance sheet | Where do I stand? | Assets, liabilities, equity, at the end of one day |

A balance sheet is a photo. An income statement is a video.

## See it work

Create these accounts, then upload the CSV under `POST /api/imports`:

`1000` Checking (Asset), `1500` Laptop (Asset), `2000` Credit card (Liability), `3000` Opening
balances (Equity), `4000` Salary (Income), `5000` Rent (Expense), `5100` Groceries (Expense)

```csv
date,description,debit,credit,amount
2026-01-01,Opening balance,1000,3000,2000
2026-01-05,January rent,5000,1000,1200
2026-01-10,Groceries on the card,5100,2000,150.25
2026-01-20,Laptop on the card,1500,2000,900
2026-01-31,January salary,1000,4000,3000
2026-02-03,Pay off some of the card,2000,1000,500
2026-02-05,February rent,5000,1000,1200
2026-02-12,Grocery refund,2000,5100,20.25
```

**Work out January on paper before you run the reports.** This is what you should get.

*Income statement, 1 to 31 January:* salary 3000, minus rent 1200 and groceries 150.25, leaves
**1649.75**.

*Balance sheet, 31 January:*

| Assets | | Liabilities and equity | |
| --- | --- | --- | --- |
| Checking | 3800.00 | Credit card | 1050.25 |
| Laptop | 900.00 | Opening balances | 2000.00 |
| | | Retained earnings | 1649.75 |
| **Total** | **4700.00** | **Total** | **4700.00** |

Two things surprise people:

- **Paying the credit card isn't an expense.** The groceries were the expense, on the day you
  bought them. Paying the card only moves money from an asset to a liability.
- **The laptop isn't an expense either.** You swapped a debt for something you own. (A real
  accountant would spread its cost over a few years. That's depreciation.)

## Why the two sides always match

Every entry has equal debits and credits. Assets and expenses grow with debits; liabilities, equity
and income grow with credits. So, over all accounts:

    assets + expenses = liabilities + equity + income

Move expenses to the other side:

    assets = liabilities + equity + (income - expenses)

The part in brackets is retained earnings. No code makes the balance sheet balance. It follows from
the rule in stage 1.

## In the code

- **`Services/AccountService.cs`, `GetTotalsAsync`** is the only query. It adds up the lines per
  account, in the database, and returns one row per account and side.
- **`Services/ReportService.cs`** arranges those totals. It has no SQL.
- `GetTotalsAsync` reads the totals **before** the accounts. Swapped around, an account created
  between the two queries would be missing from the list, and its entry would make the report look
  unbalanced for a moment.

## Questions you should be able to answer

1. What's the difference between an income statement and a balance sheet?
2. Why does the balance sheet balance? Explain it without code.
3. Can a trial balance match and the books still be wrong? *(Yes. Give two examples.)*
4. Why add up in SQL instead of loading the lines and adding them in C#?
5. Reports get slow at 50 million lines. What would you do, and what new problem does that cause?
6. `Reports_always_agree_with_each_other` uses random data and has no expected numbers. What does it
   catch that the hand-worked tests don't?

## Make it yours

Do these without AI.

1. **Break it.** In `GetTotalsAsync`, change `>= @from` to `> @from`. Two tests fail. Why does the
   random one notice?
2. **Compare two periods.** Add `compareFrom` and `compareTo` to the income statement, and return the
   change per account. What about an account that only appears in one of them?
3. **Split retained earnings** into "this year" and "earlier years".
4. **Export the trial balance as CSV.** Use CsvHelper to write it. What should happen to an account
   named `Rent, flat 2`?
