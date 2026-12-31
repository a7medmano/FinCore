# FinCore — Requirements

> Status: **delivered** · Owner: Ahmed Sobhi · Last updated: 2026-12-31

## 1. Problem

A wallet API looks easy until money is involved. The two ways it breaks are boring and
expensive:

1. **Lost updates.** Two requests read a balance of 100, both decide 80 can leave, both write 20.
   Money was created out of nothing. A `SELECT` followed by an `UPDATE` is not a balance check.
2. **Double charges.** The client times out, retries, and the customer pays twice. Nothing in the
   database said the second request was the same as the first.

Most portfolio APIs solve neither: they keep a `balance` column, decrement it in application
code, and hope. This project exists to do the opposite — enforce the ledger in the database,
then prove it with tests that run the race instead of describing it.

## 2. Goals

| # | Goal | How we know it worked |
|---|------|-----------------------|
| G1 | Money only moves as balanced double-entry postings | A journal entry whose debits and credits differ is refused in the domain; `admin/ledger/integrity` recomputes every balance from the lines |
| G2 | A balance cannot be overspent, even under concurrency | 30 concurrent transfers against one wallet: 10 accepted, 20 refused, balance exactly 0 |
| G3 | A retried request cannot charge twice | `Idempotency-Key` is required, unique per user; a replay answers `200 replayed: true` and moves nothing |
| G4 | Behaviour is proven, not claimed | 48 unit and 24 integration tests, green in CI on every push |
| G5 | Anyone can run it | `docker compose up` on a clean machine serves a seeded API, proven by a CI job |
| G6 | It runs live | <https://fincore.tryasp.net>, PostgreSQL-backed, with the ledger integrity endpoint reporting `isConsistent: true` |

## 3. Non-goals (rejected on purpose)

- Real money, a real payment provider, KYC, card storage. Funding and payouts are a **sandbox**
  guarded by a shared secret.
- Multi-currency conversion. Wallets carry a currency; a transfer must be single-currency.
- Interest, loans, scheduled payments, statements by email, statements as PDF.
- Microservices, a message broker, event sourcing, CQRS. One process, one database, one
  transaction boundary is the point.
- An admin UI or a customer front end. The contract and the reference are the interface.

## 4. Personas

| Persona | Needs |
|---------|-------|
| **Customer** | Open a wallet, fund it (sandbox), send money to another wallet, read a statement that explains every movement |
| **Admin** | See every wallet, freeze one, and check that the books balance |
| **Reviewer / interviewer** | A repo they can read in half an hour and find the concurrency reasoning, the tests that prove it, and the evidence |

## 5. Scope — what ships

| Area | In scope |
|------|----------|
| Auth | Register, login, JWT access token, rotating refresh token with family revocation, logout, `me`; roles `Customer` / `Admin` |
| Wallets | Open a wallet per currency (idempotent by construction), list, read, keyset-paginated statement |
| Transfers | Customer-to-customer transfer with a flat fee, one balanced journal entry, required `Idempotency-Key` |
| Funding | Sandbox deposit and withdrawal guarded by `X-Sandbox-Secret` |
| Admin | List every wallet, freeze, unfreeze, ledger integrity report |
| Cross-cutting | RFC 7807 errors, correlation id, rate limiting, health checks, OpenAPI document, structured logs |
| Delivery | Dockerfile, docker-compose (API + PostgreSQL), CI with four jobs, seeded demo data, live demo |

## 6. User stories and acceptance criteria

### 6.1 Authentication

**AUTH-01 — Register.** `POST /api/v1/auth/register` with an email and a password of at least 8
characters returns `201` with `accessToken`, `refreshToken`, `tokenType`, `expiresIn` and
`user { id, email, fullName, role, createdAt }`. The role is always `Customer`. A duplicate email
returns `409 duplicate-email`.

**AUTH-02 — Login.** Correct credentials return `200` with the same envelope. A wrong password and
an unknown email return the identical `401 invalid-credentials`, so the endpoint is not an oracle
for which addresses exist.

**AUTH-03 — Refresh rotation.** Every refresh returns a new pair and revokes the presented token.
Presenting a revoked token answers `401 invalid-token` **and revokes the whole family**: a stolen
token costs one sign-in, not a session.

**AUTH-04 — Logout.** Revokes the session and returns `204`; the refresh token stops working.

**AUTH-05 — Me.** `GET /api/v1/auth/me` returns the caller's profile and never a password hash.
Without a token: `401 unauthorized`; with an expired one: `401 token-expired`, so a client knows to
refresh rather than re-authenticate.

### 6.2 Wallets

**WAL-01 — Open.** `POST /api/v1/accounts` with `{ currency }` returns `201` with `id`, `code`,
`currency`, `balanceMinor`, `balance`, `status`. Opening the same currency twice returns the
wallet that already exists, with the same id: a partial unique index enforces one open wallet per
currency per customer.

**WAL-02 — Read.** `GET /api/v1/accounts` lists the caller's wallets; `GET /api/v1/accounts/{id}`
returns one. Someone else's wallet answers `404`, never `403`: a `403` would confirm the id exists.

**WAL-03 — Statement.** `GET /api/v1/accounts/{id}/statement?limit=&before=` returns lines newest
first, keyset-paginated on the line id, each with `direction`, `amountMinor`, `balanceAfterMinor`,
`reference` and `createdAt`. `limit` is 1–100, default 20; `nextCursor: null` means exhausted.
Every line's `balanceAfterMinor` is the balance immediately after that line, so a client can
verify a statement without replaying history.

### 6.3 Transfers

**TRF-01 — Move money.** `POST /api/v1/transfers` with `{ fromAccountId, toAccountId, amountMinor,
currency, description }` and an `Idempotency-Key` header returns `201` with `reference`,
`amountMinor`, `feeMinor` and `replayed: false`. The sender is debited `amount + fee`, the receiver
is credited `amount`, the fee account is credited `fee` — three lines, one balanced entry, one
transaction.

**TRF-02 — No overdraft.** A balance that cannot cover `amount + fee` answers
`409 insufficient-funds` and writes nothing.

**TRF-03 — One key, one movement.** The same key with the same body answers `200` with
`replayed: true` and moves nothing. The same key with a different body answers
`409 idempotency-key-reuse`. A missing key answers `400 idempotency-key-required`.

**TRF-04 — Guard rails.** Same wallet on both sides: `400 same-account`. Zero or negative amount:
`400 invalid-amount`. Mixed currencies: `409 currency-mismatch`. A frozen or closed wallet:
`409 account-not-active`. A row that changed under the request: `409 concurrent-update`, retry
with the same key.

**TRF-05 — Read a posting.** `GET /api/v1/transfers/{reference}` returns the entry with every
line, its direction and the balance after it.

### 6.4 Sandbox funding

**FUN-01 — Deposit.** `POST /api/v1/accounts/{id}/deposits` with `X-Sandbox-Secret` returns `201`
with a `DEP-…` reference. **FUN-02 — Withdrawal.** The same, as `WIT-…`, and it cannot take a
wallet below zero. A missing or wrong secret answers `401 invalid-sandbox-secret`; the comparison
is constant-time, and when the secret is not configured the endpoints are unavailable rather than
open. `Idempotency-Key` is honoured on both.

### 6.5 Admin

**ADM-01 — Every wallet.** `GET /api/v1/admin/accounts?email=&currency=&page=&pageSize=` lists
wallets with their owner. A customer token gets `403 forbidden`.

**ADM-02 — Freeze / unfreeze.** A frozen wallet answers `409 account-not-active` on any debit or
credit and can be unfrozen. System accounts cannot be frozen (`403`): that would stop deposits for
every customer at once.

**ADM-03 — The books balance.** `GET /api/v1/admin/ledger/integrity` recomputes every balance from
the ledger lines and returns `isConsistent`, `accountsChecked`, `journalEntriesChecked`,
`sumOfAllBalancesMinor`, `driftedAccounts` and `unbalancedEntries`. `sumOfAllBalancesMinor` is zero
because every posting has two sides.

### 6.6 Platform

**SYS-01 — Health.** `/health/live` answers `200` while the process is up and touches nothing;
`/health/ready` answers `200` only when the database answers, otherwise `503`.

**SYS-02 — Errors.** Every error is `application/problem+json` with `type`, `title`, `status`,
`detail`, `instance`, `traceId` and `code`. No stack trace, connection string or SQL text reaches
a response body.

**SYS-03 — Correlation.** Every response carries a correlation id, echoed when the client supplies
one, and the same value appears in the log line and in `problemDetails.traceId`.

**SYS-04 — Rate limiting.** Auth endpoints are limited per IP; the limit is configuration, not a
constant, so a test suite can raise it.

**SYS-05 — API document.** `/openapi/v1.json` returns an OpenAPI 3.2 document that lists every
endpoint in `docs/api-contract.md`, and `/scalar/v1` serves a browsable reference.

## 7. Non-functional requirements

| Area | Requirement |
|------|-------------|
| Correctness | Money is an integer in minor units everywhere; no `double`/`float` at any layer |
| Concurrency | Every balance change holds a row lock and is written in the same transaction as its lines; the balance can never go below zero, enforced in the domain **and** as a `CHECK` constraint |
| Security | Passwords hashed, refresh tokens hashed and rotated, sandbox secret compared in constant time, authorization on every mutating route, no secret in git |
| Reliability | A transfer is one transaction: either all three lines are written or none is |
| Observability | Structured logs with correlation id; health endpoints; an integrity endpoint that can prove the ledger |
| Portability | `docker compose up` on a clean machine with a seeded database, no manual steps |
| Maintainability | Unit tests for the domain rules, integration tests for every endpoint group against a real PostgreSQL |

## 8. Domain invariants

1. Every journal entry balances: sum of debits equals sum of credits, checked before the database
   sees it.
2. An account's `balance` is a cache of its ledger lines and is written in the same transaction.
3. A balance cannot go below zero.
4. A refresh token is single-use; reuse revokes the family.
5. `Idempotency-Key` is unique per user; a replay returns the first result.
6. One open wallet per currency per customer.
7. A frozen account moves nothing in either direction.

## 9. Definition of Done (project level)

1. Every story in §6 implemented, with tests.
2. `docs/architecture.md` matches the code (diagram, schema, decisions).
3. Schema created by EF Core migrations, with seed data.
4. Authentication tested end to end (register, login, refresh rotation, authorization).
5. Unit tests for the domain rules.
6. Integration tests for every endpoint group against a real database.
7. One concurrency proof per failure mode: the race for a balance, and a replayed request.
8. Security review documented (`docs/security-review.md`).
9. `docker compose up` works from a clean machine — a CI job runs it on a fresh runner.
10. CI runs build + tests on every push.
11. Live demo URL, PostgreSQL-backed, seeded.
12. README with screenshots, endpoint table, run instructions; API docs published.
13. Repository structure documented in `docs/` (this file, architecture, contract, security,
    read-first).

## 10. Assumptions

| # | Assumption | If it turns out wrong |
|---|-----------|------------------------|
| A1 | One currency per wallet, no conversion | A conversion table and a rate source become a dependency, and the fee model changes |
| A2 | The flat fee is configuration, not a rule | Tiered pricing needs a fee policy object and its own tests |
| A3 | Funding is a sandbox | A real provider means webhooks, signature verification and a reconciliation job |
| A4 | Free PostgreSQL hosting is enough for the demo | A SQL Server deployment needs a second migration set, as FreshCart API has |
