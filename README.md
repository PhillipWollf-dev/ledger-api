# Ledger API

A double-entry accounting service. Every movement of money is recorded as a debit to one
account and an equal credit to another, so the books always balance.

**Stack:** C# / .NET 10 (LTS), ASP.NET Core Web API, ASP.NET Core Identity + JWT, Entity
Framework Core, PostgreSQL 16, xUnit + Testcontainers.

> **Status: stage 3 of 6.** Not ready for the public internet yet: rate limiting comes with
> deployment in stage 6.

## Run it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Docker.

```bash
docker compose up -d                                  # PostgreSQL on port 5433
dotnet tool restore                                   # the EF Core command-line tool
dotnet ef database update --project src/Ledger.Api    # create the tables
dotnet run --project src/Ledger.Api
```

Open <http://localhost:5046/swagger>. Register, log in, then click **Authorize** and paste the
`accessToken`. Every other endpoint needs it.

Locally the token signing key is random and changes on each start, so a restart signs you out.
To stay signed in, save a key of your own outside the repo:

```bash
dotnet user-secrets init --project src/Ledger.Api
dotnet user-secrets set "Jwt:Key" "<at least 32 random characters>" --project src/Ledger.Api
```

In production, set it as the environment variable `Jwt__Key`. The app won't start without one.

```bash
dotnet test    # starts its own throwaway PostgreSQL, so only Docker has to be running
```

## Endpoints

| Method and path | What it does |
| --- | --- |
| `POST /api/auth/register` | Create a user (password: 12-128 characters) |
| `POST /api/auth/login` | Get an access token, valid for 60 minutes |
| `POST /api/accounts` | Create an account (Asset, Liability, Equity, Income or Expense) |
| `GET /api/accounts`, `GET /api/accounts/{id}` | List accounts, get one |
| `PUT /api/accounts/{id}` | Change the code or name. Send the `version` you last read |
| `GET /api/accounts/balances?asOf=` | Every account's balance at the end of a day |
| `GET /api/accounts/{id}/balance?asOf=` | One account's balance |
| `POST /api/journal-entries` | Post a balanced entry. Needs an `Idempotency-Key` header |
| `POST /api/journal-entries/{id}/reverse` | Cancel an entry with its mirror image |
| `GET /api/journal-entries?from=&to=&accountId=&page=&pageSize=` | List entries, newest first |
| `GET /api/journal-entries/{id}` | Get one entry |
| `GET /api/audit-log?entityId=&page=&pageSize=` | Every change to your books, newest first |

Errors are JSON [problem details](https://www.rfc-editor.org/rfc/rfc9457): **400** the request
is malformed, **401** no valid token, **404** not found (or someone else's), **409** it
conflicts with what's already there (a taken code or email, an old `version`, an entry that's
already reversed), **422** the request is valid JSON but breaks an accounting rule.

**Retrying safely:** make a new `Idempotency-Key` (a GUID) for each new entry, and send the same
key again if you didn't get an answer. You get the original entry back, plus the header
`Idempotency-Replayed: true`.

## Design decisions

- **"Debits equal credits" is enforced twice.** `JournalEntry.Create` gives callers a clear
  message. A deferred PostgreSQL trigger refuses an unbalanced entry at commit, even from a
  script that bypasses the API.
- **Ownership is a query filter, not something to remember.** `LedgerDbContext` adds
  "belongs to the signed-in user" to every query for accounts and entries. With nobody signed
  in, queries return nothing.
- **Someone else's data returns 404, not 403.** A 403 would confirm that the id exists.
- **Endpoints are locked by default.** The fallback policy requires a token unless an endpoint
  says `[AllowAnonymous]`. A test walks the route table to check it.
- **Access tokens can't be revoked early.** The API doesn't look the user up on each request,
  so a stolen token works until it expires, up to 60 minutes. Refresh tokens or a check of
  Identity's security stamp would close that gap, at the cost of more code or a query per request.
- **Login failures all look the same**, and an unknown email still costs one password hash, so
  neither the message nor the timing reveals who has an account. Registration does reveal it
  (409); hiding that needs email confirmation, which is out of scope.
- **Balances are calculated, never stored.** They're summed from the journal lines, so they
  can't disagree with the history, and two entries at once can't overwrite each other's total.
  The cost is a bigger query as the ledger grows; monthly snapshots would be the fix if that
  ever becomes slow.
- **Posting needs an idempotency key.** The key is stored on the entry itself with a unique
  index, so saving the entry and using up the key are one step. There's no moment when one has
  happened without the other. Reusing a key for a different entry is an error, not a replay.
- **Optimistic concurrency for account edits.** The caller sends the version it read, and the
  `UPDATE` only matches that version. Nothing is locked while someone is editing; the slower
  editor gets a 409. The version is PostgreSQL's own `xmin` column, so there's no extra column
  to maintain.
- **History is permanent.** Mistakes are fixed with a reversing entry, dated today by default so
  that reports for past periods don't change. An entry can be reversed once. Triggers refuse
  `UPDATE` and `DELETE` on entries, lines and the audit log, even from a script. (A database
  administrator can still disable a trigger; in production the app should use a lesser role.)
- **The audit log is written in `SaveChanges`**, in the same transaction as the change, so no
  code path can forget it and a failed change leaves no trace.
- **Money is `decimal` in C# and `numeric` in PostgreSQL.** Both are exact; `double` is not.
  Amounts with more than 2 decimal places are rejected rather than rounded.
- **One currency.** Mixing currencies needs exchange rates and is out of scope.
- **Unique indexes decide duplicates**, not a "does it exist?" query, which two simultaneous
  requests could both pass.
- **Tests use real PostgreSQL.** EF Core's in-memory provider ignores constraints and triggers.
  Race tests hold a table lock until every request is waiting at its write, so they collide on
  every run instead of by luck.

## Roadmap

- [x] **1. Accounts, journal entries, balances**
- [x] **2. Login (Identity + JWT); each user sees only their own books**
- [x] **3. Idempotency keys, optimistic concurrency, reversing entries, audit log**
- [ ] 4. Recurring entries in the background, CSV import
- [ ] 5. Trial balance, income statement, balance sheet
- [ ] 6. CI, rate limiting, deploy to Azure
