# Ledger API

A double-entry accounting service. Every movement of money is recorded as a debit to one
account and an equal credit to another, so the books always balance.

**Stack:** C# / .NET 10 (LTS), ASP.NET Core Web API, Entity Framework Core, PostgreSQL 16,
xUnit + Testcontainers.

> **Status: stage 1 of 6.** There is no login yet, so run it on your own machine only.

## Run it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Docker.

```bash
docker compose up -d                                  # PostgreSQL on port 5433
dotnet tool restore                                   # the EF Core command-line tool
dotnet ef database update --project src/Ledger.Api    # create the tables
dotnet run --project src/Ledger.Api
```

Open <http://localhost:5046/swagger> to try every endpoint.

```bash
dotnet test    # starts its own throwaway PostgreSQL, so only Docker has to be running
```

## Endpoints

| Method and path | What it does |
| --- | --- |
| `POST /api/accounts` | Create an account (Asset, Liability, Equity, Income or Expense) |
| `GET /api/accounts`, `GET /api/accounts/{id}` | List accounts, get one |
| `GET /api/accounts/balances?asOf=` | Every account's balance at the end of a day |
| `GET /api/accounts/{id}/balance?asOf=` | One account's balance |
| `POST /api/journal-entries` | Post a balanced entry |
| `GET /api/journal-entries?from=&to=&accountId=&page=&pageSize=` | List entries, newest first |
| `GET /api/journal-entries/{id}` | Get one entry |

Errors are JSON [problem details](https://www.rfc-editor.org/rfc/rfc9457): **400** the request
is malformed, **404** not found, **409** the account code is taken, **422** the request is valid
JSON but breaks an accounting rule.

## Design decisions

- **"Debits equal credits" is enforced twice.** `JournalEntry.Create` gives callers a clear
  message. A deferred PostgreSQL trigger refuses an unbalanced entry at commit, even from a
  script that bypasses the API.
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
- [ ] 2. Login (Identity + JWT); each user sees only their own books
- [ ] 3. Idempotency keys, optimistic concurrency, reversing entries, audit log
- [ ] 4. Recurring entries in the background, CSV import
- [ ] 5. Trial balance, income statement, balance sheet
- [ ] 6. CI, deploy to Azure
