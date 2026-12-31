# FinCore

A financial API where the money is the point: every movement is a double-entry posting, every
balance is protected by a database lock, and a retried request cannot charge twice.

.NET 11 · ASP.NET Core Minimal APIs · EF Core 11 · PostgreSQL · xUnit · Docker

**Live:** <https://fincore.tryasp.net> · API reference at <https://fincore.tryasp.net/scalar/v1> ·
OpenAPI document at <https://fincore.tryasp.net/openapi/v1.json> · health at
<https://fincore.tryasp.net/health/ready>

> **Status:** deployed over HTTPS and connected to a real PostgreSQL, and the pipeline is green on
> every push. 48 unit tests and 24 integration tests pass against a real database in CI, and the
> live ledger integrity endpoint reports `isConsistent: true` over every account and every posting.

---

## What the running service looks like

The live landing page, which is what a visitor gets at the host root:

![The live landing page](docs/screenshots/landing-page.png)

The reference at `/scalar/v1`, generated from the OpenAPI document the API produces:

![The API reference on the live deployment](docs/screenshots/api-reference.png)

## Continuous integration

Every push runs four jobs on GitHub Actions, and all four are green:

| Job | What it proves |
|-----|----------------|
| `build + unit + integration` | `dotnet format --verify-no-changes`, a warnings-as-errors build, then the unit suite and the integration suite against a real PostgreSQL service |
| `the migrations match the model` | the migration set has not drifted from the EF Core model |
| `the image builds` | the multi-stage Dockerfile builds |
| `docker compose up on a clean machine` | `.env.example` → `docker compose up` serves an API whose `/health/ready` answers, on a fresh runner |

Latest run: <https://github.com/a7medmano/FinCore/actions/workflows/ci.yml>

---

## The problem this project answers

A ledger is not a list of rows that say "balance". It is a set of postings that must add up, and
the two ways such a system usually breaks are boring and expensive:

1. **Lost updates.** Two requests read a balance of 100, both decide 80 can leave, both write 20.
   Money was created out of nothing. A `SELECT` followed by an `UPDATE` is not a balance check.
2. **Double charges.** The client times out, retries, and the customer pays twice. Nothing in the
   database said the second request was the same as the first.

FinCore handles both at the level where they can actually be enforced - the database - and then
proves it with tests that run the race instead of describing it.

## What is here

| Piece | Where |
| --- | --- |
| Domain: accounts, journal entries, ledger lines, money | `src/FinCore.Domain` |
| Persistence: EF Core model, configurations, seeder, health check | `src/FinCore.Infrastructure` |
| API: auth, wallets, transfers, funding, admin, OpenAPI | `src/FinCore.Api` |
| Schema history | `src/FinCore.Migrations.PostgreSql` |
| Unit and integration tests | `tests/FinCore.Tests` |
| Decisions and trade-offs | `docs/architecture.md` |
| Request/response contract | `docs/api-contract.md` |
| Threat model and what was checked | `docs/security-review.md` |
| Start here if you are the person who has to maintain it | `docs/read-first.md` |

## The four rules the ledger keeps

1. **Every posting balances.** A journal entry's debits must equal its credits, or it is not
   written. The check runs in the domain, before the database sees anything.
2. **Every balance change is explained by lines.** The account's balance is a cache of its ledger
   lines, written in the same transaction. `GET /api/v1/admin/ledger/integrity` recomputes every
   balance from the lines and reports any drift.
3. **A balance cannot go below zero.** Enforced in the domain and again as a `CHECK` constraint.
4. **Nothing moves twice.** `Idempotency-Key` is required on transfers, unique per user, and a
   replay answers with the entry the first request produced (200, not 201).

## Endpoints

| Method | Path | What it does |
| --- | --- | --- |
| POST | `/api/v1/auth/register` | Create a customer, get tokens |
| POST | `/api/v1/auth/login` | Exchange credentials for tokens |
| POST | `/api/v1/auth/refresh` | Rotate a refresh token (reuse kills the session) |
| POST | `/api/v1/auth/logout` | Revoke the session |
| GET | `/api/v1/auth/me` | Read the current user |
| POST | `/api/v1/accounts` | Open a wallet in a currency |
| GET | `/api/v1/accounts` | List your wallets |
| GET | `/api/v1/accounts/{id}` | Read one wallet |
| GET | `/api/v1/accounts/{id}/statement` | Page through its ledger lines |
| POST | `/api/v1/transfers` | Move money between wallets (needs `Idempotency-Key`) |
| GET | `/api/v1/transfers/{reference}` | Read a posting with every line |
| POST | `/api/v1/accounts/{id}/deposits` | Sandbox funding (needs `X-Sandbox-Secret`) |
| POST | `/api/v1/accounts/{id}/withdrawals` | Sandbox payout |
| GET | `/api/v1/admin/accounts` | Every wallet, with its owner |
| POST | `/api/v1/admin/accounts/{id}/freeze` | Stop an account moving money |
| POST | `/api/v1/admin/accounts/{id}/unfreeze` | Let it move again |
| GET | `/api/v1/admin/ledger/integrity` | Recompute every balance and report drift |
| GET | `/health/live`, `/health/ready` | Liveness, readiness |

Money is an integer in the currency's minor unit (`amountMinor: 125000` is 1,250.00 EGP). No
decimal strings, no floats: a client that parses money into a `double` is a client that will
lose a piastre.

## Run it

```bash
cp .env.example .env      # fill in the passwords and the signing key
docker compose up --build
```

The API answers on <http://localhost:5080>, the OpenAPI document is at
`/openapi/v1.json`, and a browsable reference is at `/scalar/v1`. On startup it applies the
migrations and seeds the system accounts, an admin and one demo customer.

Without Docker:

```bash
export ConnectionStrings__Default="Host=localhost;Port=5432;Database=fincore;Username=...;Password=..."
export Jwt__SigningKey="$(openssl rand -base64 48)"
export Sandbox__Secret="local-dev-secret"
dotnet run --project src/FinCore.Api
```

## What has been proven, and where

| Claim | Evidence |
| --- | --- |
| The site is served over HTTPS | `*.tryasp.net` Let's Encrypt certificate, valid 2026-12-04 → 2027-03-04 |
| The API runs on real infrastructure | `GET https://fincore.tryasp.net/health/ready` → `{"status":"Healthy","checks":[{"name":"database","status":"Healthy"}]}` |
| A transfer moves money, charges a fee and posts one balanced entry | `POST /api/v1/transfers` → `201`, `feeMinor: 250`, sender `2,375,000 → 2,364,750`, receiver `0 → 10,000` |
| A retry cannot charge twice | the same `Idempotency-Key` replayed → `200` with `replayed: true`, balances unchanged |
| The ledger adds up on the live database | `GET /api/v1/admin/ledger/integrity` → `{"isConsistent":true,"accountsChecked":7,"journalEntriesChecked":4,"sumOfAllBalancesMinor":0,"driftedAccounts":[],"unbalancedEntries":[]}` |
| 30 concurrent transfers cannot overspend a wallet | integration test: 10 accepted, 20 refused, sender 0, receiver 1,000 |
| 30 concurrent deposits lose nothing | integration test: final balance exactly 3,000 |
| The pipeline is green on every push | four CI jobs — format, build, unit + integration, migrations, image, compose — <https://github.com/a7medmano/FinCore/actions/workflows/ci.yml> |

## Tests

```bash
dotnet test tests/FinCore.Tests -c Release --filter Category=Unit
TEST_DATABASE_CONNECTION="Host=...;Database=postgres;Username=...;Password=..." \
  dotnet test tests/FinCore.Tests -c Release --filter Category=Integration
```

The integration suite creates a database of its own, migrates it with the real migrations, runs
against the real HTTP pipeline, and drops it afterwards. When `TEST_DATABASE_CONNECTION` is not
set those tests are skipped rather than passing against nothing.

## Layout

```
src/FinCore.Domain            entities and rules, no framework references at all
src/FinCore.Infrastructure    EF Core, security, persistence
src/FinCore.Api               endpoints, contracts, application services
src/FinCore.Migrations.PostgreSql   the schema history
tests/FinCore.Tests           unit + integration
docs/                         requirements, architecture, contract, security, read-first
docs/screenshots/             the live landing page and API reference, as they render
```

## License

MIT. See `LICENSE`.
