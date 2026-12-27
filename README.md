# Ledger API

A double-entry accounting service. Every movement of money is recorded as a debit to one
account and an equal credit to another, so the books always balance.

**Stack:** C# / .NET 10 (LTS), ASP.NET Core Web API, ASP.NET Core Identity + JWT, Entity
Framework Core, PostgreSQL 16, xUnit + Testcontainers.

> **Status: stage 2 of 6.** Not ready for the public internet yet: rate limiting comes with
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
| `GET /api/accounts/balances?asOf=` | Every account's balance at the end of a day |
| `GET /api/accounts/{id}/balance?asOf=` | One account's balance |
| `POST /api/journal-entries` | Post a balanced entry |
| `GET /api/journal-entries?from=&to=&accountId=&page=&pageSize=` | List entries, newest first |
| `GET /api/journal-entries/{id}` | Get one entry |

Errors are JSON [problem details](https://www.rfc-editor.org/rfc/rfc9457): **400** the request
is malformed, **401** no valid token, **404** not found (or someone else's), **409** the account
code or email is taken, **422** the request is valid
JSON but breaks an accounting rule.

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
  can't disagree with the history. The cost is a bigger query as the ledger grows; monthly
  snapshots would be the fix if that ever becomes slow.
- **Money is `decimal` in C# and `numeric` in PostgreSQL.** Both are exact; `double` is not.
  Amounts with more than 2 decimal places are rejected rather than rounded.
- **One currency.** Mixing currencies needs exchange rates and is out of scope.
- **Posted entries have no update or delete endpoint.** Reversing entries come in stage 3.
- **The unique index decides duplicate account codes**, not a "does it exist?" query, which
  two simultaneous requests could both pass.
- **Tests use real PostgreSQL.** EF Core's in-memory provider ignores constraints and triggers.

## Roadmap

- [x] **1. Accounts, journal entries, balances**
- [x] **2. Login (Identity + JWT); each user sees only their own books**
- [ ] 3. Idempotency keys, optimistic concurrency, reversing entries, audit log
- [ ] 4. Recurring entries in the background, CSV import
- [ ] 5. Trial balance, income statement, balance sheet
- [ ] 6. CI, rate limiting, deploy to Azure
