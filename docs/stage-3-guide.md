# Stage 3 guide: correctness under pressure

Everything here answers one question: **what if two things happen at the same time, or the same
thing happens twice?**

## Upgrading from stage 2

Nothing is erased. Apply the new migration:

```bash
dotnet ef database update --project src/Ledger.Api
```

Two things changed for callers: `POST /api/journal-entries` now needs an `Idempotency-Key` header
(Swagger shows a box for it), and accounts have a `version`. The audit log starts now, so
changes made before the upgrade aren't in it.

## 1. The request that was sent twice

You post an entry. It's saved, but the Wi-Fi drops before the answer arrives. Did it work? You
send it again, and without protection you've paid the rent twice.

**The fix: `Services/JournalService.cs`, `PostAsync`.** The caller invents a key for each new
entry and repeats it on a retry.

- *Usual case:* the key is already in the database, so return that entry.
- *Rare case:* both copies arrive together and neither sees the other. Both try to insert. The
  unique index on `(UserId, IdempotencyKey)` lets one in, and the other gets an error, which we
  catch and turn into the same answer.

The lesson: **a check followed by a write is not safe on its own.** Only the database sees both.

## 2. Two people editing the same thing

You and a coworker both open an account called "Chekcing". You fix the spelling. They change
the code, but their screen still has the old name, so saving it undoes your fix. Neither of you
sees an error. This is called a **lost update**.

**The fix: `Services/AccountService.cs`, `UpdateAsync`.** Every account has a version that changes
on each update, and you send back the one you read. EF Core turns it into
`UPDATE … WHERE "Id" = … AND xmin = …`. If someone got there first, no row matches, EF Core throws
`DbUpdateConcurrencyException`, and the caller gets a 409.

It's called *optimistic* because it assumes clashes are rare and only checks at the end.
*Pessimistic* locking makes everyone else wait instead.

**Why don't balances need this?** Because there's no stored balance to overwrite. Adding a line
never touches another line. `Many_entries_at_once_to_the_same_accounts_all_count` proves it.

## 3. Mistakes stay visible

Accountants don't use erasers. `Domain/JournalEntry.cs`, `CreateReversal`, makes the mirror image:

| | Rent (expense) | Checking (asset) |
| --- | --- | --- |
| The mistake, 1 Jan | Debit 1200 | Credit 1200 |
| The reversal, 1 Feb | Credit 1200 | Debit 1200 |

January's report still says what it said in January. From 1 February the two cancel out.

## 4. Who changed what

`Data/LedgerDbContext.cs` overrides `SaveChanges`. It looks at what's about to be saved and adds
an audit event for each change. One `SaveChanges` is one transaction, so both are saved or
neither is.

## Questions you should be able to answer

1. A payment request times out. How do you make it safe to retry?
2. Why isn't "check whether the key exists, then insert" enough by itself?
3. Why store the idempotency key on the entry instead of in its own table?
4. What's a lost update? Explain optimistic and pessimistic locking, and when you'd pick each.
5. Why don't balances need a row version in this design? When would they?
6. Why a reversing entry instead of `DELETE`?
7. Why write the audit event inside `SaveChanges` rather than in each service?
8. Why does reversing an entry not need an idempotency key?

## Make it yours

Do these without AI.

1. **Break it.** In `PostAsync`, delete the `try`/`catch` so only the first check is left. Which
   test fails? What would a real caller see?
2. **Read `Collide` in `tests/Ledger.Tests/LedgerApi.cs`** and explain how it forces the race. Why
   is `Task.WhenAll` not enough?
3. **Cause a 409 by hand.** In Swagger, read an account, update it twice with the same `version`,
   and look at the second answer.
4. **Add an `Archived` flag to accounts.** New entries can't use an archived account, old ones
   still count. Does your change show up in the audit log without extra code? Then ask yourself:
   what if someone archives an account at the same moment as an entry is posted to it?
