# Stage 1 guide: accounts, entries, balances

## The accounting, in one minute

Five account types. Each has a **normal side**, the side that makes it grow:

| Grows with a debit | Grows with a credit |
| --- | --- |
| Asset (checking), Expense (rent) | Liability (credit card), Equity, Income (salary) |

- Get paid $3,000: **debit** Checking, **credit** Salary.
- Buy $45 of food on a card: **debit** Food, **credit** Credit card.
- Pay the card: **debit** Credit card, **credit** Checking.

"Credit" doesn't mean "good" or "money in". It's just the right-hand side.

## Follow one request through the code

`POST /api/journal-entries`:

1. **`Program.cs`**: the middleware pipeline. The request passes through the exception
   handler and reaches the controller.
2. **`Contracts/JournalEntries.cs`**: the JSON becomes a `PostJournalEntryRequest`. A missing
   or badly typed field stops here with 400.
3. **`Controllers/JournalEntriesController.cs`**: thin on purpose. HTTP in, HTTP out.
4. **`Services/JournalService.cs`**: builds the entry, checks the accounts exist, saves.
5. **`Domain/JournalEntry.cs`**: the accounting rules. It knows nothing about HTTP or SQL, so
   `JournalEntryTests` can test it in milliseconds.
6. **`Data/LedgerDbContext.cs`**: how the classes map to tables. `SaveChangesAsync` writes the
   entry and all its lines in one transaction.
7. **`Data/Migrations/…_EnforceBalancedEntries.cs`**: the trigger checks the entry at commit.

If step 5 throws `LedgerRuleException`, `LedgerRuleExceptionHandler.cs` turns it into 422.

## Try it by hand

At <http://localhost:5046/swagger>:

1. Create `1000 Checking` (Asset) and `4000 Salary` (Income). Copy both ids.
2. Post an entry: debit Checking 3000, credit Salary 3000. You get **201**.
3. Change one amount to 2999.99 and post again. You get **422** and the two totals.
4. Get the balances with `asOf` before and after the entry's date.

## Questions you should be able to answer

Try each out loud before opening the file.

1. Why `decimal` and not `double`? *(Run `0.1 + 0.2 == 0.3` with both.)*
2. Why does the trigger have to be `DEFERRED`? *(the migration)*
3. Why are the services `Scoped` and not `Singleton`? *(What does a `DbContext` hold, and is it
   safe to share between requests?)*
4. Why catch `UniqueViolation` instead of checking whether the code exists first?
   *(`AccountService.CreateAsync`; the test sends 8 requests at once.)*
5. Why are the setters private and the constructors hidden? *(What could other code do if they
   weren't?)*
6. What does `AsNoTracking()` turn off, and why is that fine for reads?
7. What's the difference between 400 and 422 here?
8. Why isn't the balance a column on `Accounts`? What would you gain and lose?

## Make it yours

Do these without AI. Each one is small, and each teaches part of the stack.

1. **Break it.** Delete the `debits != credits` check and run the tests. Which fail? Which API
   test now gets a 500, and what stopped the bad data? Put it back.
2. **Add a field.** Give `JournalLine` an optional `Memo` (max 200 characters): domain,
   contract, mapping, migration, test.
3. **Add a filter.** `GET /api/accounts?type=Expense`, with a test written first.
4. **Rewrite `JournalEntry.Create` from an empty file** until `JournalEntryTests` passes.
