# Ledger API

[![CI](../../actions/workflows/ci.yml/badge.svg)](../../actions/workflows/ci.yml)

A double-entry accounting service in C# / .NET 10. Every movement of money is a debit to one account
and an equal credit to another, so the books always balance, even when requests are retried, arrive
at the same moment, or go around the API.

- **Balanced by construction:** the domain model refuses an unbalanced entry, and so does PostgreSQL.
- **Safe to retry:** idempotency keys, enforced by unique indexes rather than by checks that can race.
- **Permanent history:** mistakes are reversed, never edited, and every change is in an audit log.
- **Private by default:** Identity + JWT login, and a query filter that limits every query to its user.
- **Works while you sleep:** a background job posts recurring entries, once each, even after downtime
  or on several servers.
- **Reports:** trial balance, income statement and balance sheet.
- **Tested where it counts:** over 140 tests, most against real PostgreSQL in Docker. Race conditions
  are forced, not hoped for.

**Stack:** ASP.NET Core Web API, Entity Framework Core, ASP.NET Core Identity, PostgreSQL 16,
CsvHelper, xUnit, Testcontainers, GitHub Actions, Azure (Bicep).

```mermaid
flowchart LR
    client([Client]) -->|JWT| limits[Rate limits] --> controllers[Controllers] --> services[Services]
    worker[Background job] --> domain
    services --> domain[Domain model:<br/>the accounting rules]
    domain --> ef[EF Core:<br/>owner filter, audit log]
    ef --> db[(PostgreSQL:<br/>constraints, triggers)]
```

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
| `POST /api/recurring-entries` | Schedule a weekly, monthly or yearly entry. Needs an `Idempotency-Key` header |
| `GET /api/recurring-entries`, `GET /api/recurring-entries/{id}` | List schedules, get one |
| `POST /api/recurring-entries/{id}/stop` | Stop a schedule. Posted entries stay |
| `POST /api/imports` | Import entries from a CSV file (form field `file`) |
| `GET /api/reports/trial-balance?asOf=` | Every balance in a debit or credit column. The totals must match |
| `GET /api/reports/income-statement?from=&to=` | Income, expenses and net income for a period |
| `GET /api/reports/balance-sheet?asOf=` | What you own, what you owe, and the difference |
| `GET /api/audit-log?entityId=&page=&pageSize=` | Every change to your books, newest first |

Errors are JSON [problem details](https://www.rfc-editor.org/rfc/rfc9457): **400** the request
is malformed, **401** no valid token, **404** not found (or someone else's), **409** it
conflicts with what's already there (a taken code or email, an old `version`, an entry that's
already reversed), **413** too big, **422** the request is valid JSON but breaks an accounting rule, **429** too many requests (wait for
`Retry-After` seconds).

**Retrying safely:** make a new `Idempotency-Key` (a GUID) for each new entry, and send the same
key again if you didn't get an answer. You get the original entry back, plus the header
`Idempotency-Replayed: true`.

### CSV format

```csv
date,description,debit,credit,amount
2026-01-01,January salary,1000,4000,3000
2026-01-02,"Rent, flat 2",5000,1000,1200.50
```

`debit` and `credit` are account codes. Columns can be in any order. The limits are 1 MB and 5,000
rows, saved as UTF-8. If any row is wrong, nothing is imported and the answer lists the lines to
fix. **Excel often changes dates to its own format when it saves a CSV.** Set the date column's
format to `yyyy-mm-dd` first.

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
  The cost is a bigger query as the ledger grows. With 200,000 entries, a trial balance took
  about 0.1 seconds in a small cloud container. Monthly snapshots would be the fix if that ever
  becomes slow.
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
- **The background job can run twice, or not at all for a week.** What's due is in the database,
  not in memory. Posting an entry and moving the schedule on is one transaction, and a unique
  index allows one entry per schedule and date. So a restart loses nothing, two servers can't
  double-post, and missed dates are caught up. (On hosting that puts idle apps to sleep, entries
  arrive when it wakes, with the right dates.)
- **The job acts as one user at a time.** It looks across users only to find which schedules are
  due, then sets the owner for each, so the normal ownership filter applies to its work.
  `CurrentUser.ActAs` refuses to run during a web request.
- **Schedule dates count from the start date**, so the 31st becomes 28 February and then goes
  back to 31 March. "Today" is UTC. Schedules have one debit and one credit, and can't be
  edited: stop one and create another.
- **An import is all or nothing, and the file is its own idempotency key.** Its SHA-256 hash is
  unique per user, so uploading it twice posts it once. A file with *some* of the same rows is a
  different file, so those rows are posted again.
- **CSV dates and amounts have one accepted format.** `03/04/2026` is March or April depending on
  the country, and guessing wrong would put money in the wrong month.
- **The audit log is written in `SaveChanges`**, in the same transaction as the change, so no
  code path can forget it and a failed change leaves no trace.
- **Reports are views of the same totals.** All three use one method that adds up lines per
  account, so they can't disagree. A test posts hundreds of random entries and checks that assets
  equal liabilities plus equity every month, and that each month's net income is exactly how much
  retained earnings grew.
- **No year-end closing.** Traditional books move each year's profit into an equity account.
  Here retained earnings is calculated on the balance sheet, so there's nothing to run or forget.
- **Money is `decimal` in C# and `numeric` in PostgreSQL.** Both are exact; `double` is not.
  Amounts with more than 2 decimal places are rejected rather than rounded.
- **One currency.** Mixing currencies needs exchange rates and is out of scope.
- **Unique indexes decide duplicates**, not a "does it exist?" query, which two simultaneous
  requests could both pass.
- **Rate limits come in three sizes:** 120 requests a minute per user, 10 logins a minute per IP
  address, and 5 imports a minute per user. Lockout protects one account from many guesses; the
  login limit stops one address from trying many accounts. The counts are in memory, so several
  servers would need a shared store such as Redis.
- **Deployment has no stored password.** GitHub Actions proves its identity to Azure with a
  short-lived token (OpenID Connect), and may only update this one app, only from `main`.
- **Migrations run when the app starts**, behind a setting. That suits one small app. A bigger team
  would run them as a separate step, with a database user the app itself doesn't have.
- **Tests use real PostgreSQL.** EF Core's in-memory provider ignores constraints and triggers.
  Race tests hold a table lock until every request is waiting at its write, so they collide on
  every run instead of by luck.

## Roadmap

Each stage has a guide in `docs/` that explains how it works and why.

- [x] **1. Accounts, journal entries, balances**
- [x] **2. Login (Identity + JWT); each user sees only their own books**
- [x] **3. Idempotency keys, optimistic concurrency, reversing entries, audit log**
- [x] **4. Recurring entries in the background, CSV import**
- [x] **5. Trial balance, income statement, balance sheet**
- [x] **6. CI, rate limiting, Azure setup** (steps in [docs/deploy-azure.md](docs/deploy-azure.md))
