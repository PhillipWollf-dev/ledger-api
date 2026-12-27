# Stage 4 guide: background work and CSV import

## Upgrading from stage 3

Nothing is erased. Apply the new migration:

```bash
dotnet ef database update --project src/Ledger.Api
```

## 1. Work that happens when nobody asks

So far, code only ran because a request arrived. Rent is due on the 1st whether or not you open
the app, so something has to run by itself.

- **`Background/RecurringEntryWorker.cs`** is a `BackgroundService`. ASP.NET Core starts it with the
  app. It's a loop: do the work, wait 5 minutes, repeat.
- **`Background/RecurringEntryPoster.cs`** does the work: find the schedules that are due, and post
  each one.
- **`Domain/RecurringEntry.cs`** knows the dates and nothing about databases or timers.

They're separate so each can be tested alone. The date tests need no database, and the posting
tests don't wait 5 minutes.

### What could go wrong, and what handles it

| Problem | What handles it |
| --- | --- |
| The app was off for two weeks | The `while` loop posts each missed date |
| It crashes halfway | The entry and the schedule's next date are saved in one transaction |
| Two servers run the job at once | Unique index on schedule + date, and a row version |
| You press stop as it posts | The row version: one side loses, and `StopAsync` tries again |
| One schedule is broken | `try`/`catch` around each schedule; the rest still post |
| The database is down | `try`/`catch` around the run; it tries again in 5 minutes |

### Two traps worth remembering

1. **Lifetimes.** The worker is a *singleton* (one for the whole app), but `DbContext` is *scoped*
   (one per request). A singleton holding a `DbContext` would share it for ever, across threads. So
   the poster takes `IServiceScopeFactory` and makes a short-lived scope for each piece of work.
2. **Who am I?** Stage 2 finds the user from the request's token. A background job has no request,
   so the ownership filter would hide everything. `CurrentUser.ActAs(ownerId)` sets the owner, and
   refuses to run during a real request, so it can't become a way around login.

## 2. CSV import

**`Services/ImportService.cs`** reads the file, checks every row, and saves everything in one
transaction or nothing at all. If row 300 is wrong, you don't want to work out which 299 went in.

It uses the CsvHelper library because CSV is harder than `line.Split(',')`: `"Rent, flat 2"` is one
value with a comma inside it.

The file's **hash** is a fingerprint: the same bytes always give the same hash. It's stored with a
unique index, so uploading a file twice returns the first import. It's the stage 3 idempotency
idea without a header.

### Try it

Create accounts with codes `1000` (Asset) and `5000` (Expense). Save this as `test.csv`, and upload it
in Swagger under `POST /api/imports`. Then upload it again, and then break a row.

```csv
date,description,debit,credit,amount
2026-01-02,Groceries,5000,1000,54.20
2026-01-05,"Rent, flat 2",5000,1000,1200
```

## Questions you should be able to answer

1. What's the difference between singleton, scoped and transient? Why can't the worker take a
   `DbContext` in its constructor?
2. Your job runs on two servers. How do you stop it doing everything twice?
3. What happens if an exception escapes `ExecuteAsync`?
4. Why store the next date in the database instead of in a timer?
5. Why does adding one month at a time to 31 January go wrong?
6. Why is the import all or nothing? When would partial success be better?
7. Why refuse `03/04/2026` instead of accepting it?
8. The import runs inside the request. At what size would you move it to a background job, and
   what would the endpoint return instead?

## Make it yours

Do these without AI.

1. **Break it.** In `RecurringEntry.DateOf`, make monthly dates add a month to `NextDate` instead.
   Read the test that fails.
2. **Add a `Quarterly` frequency.** Write the test first. How many files did you have to change?
3. **Add `POST /api/imports/{id}/reverse`**, which reverses every entry from an import. What
   should happen if some are already reversed?
4. **Make the 5-minute interval a setting** in `appsettings.json`. What should happen if someone
   sets it to 0?
