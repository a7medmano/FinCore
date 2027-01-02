# FinCore against a real fintech platform

Ahmed's note was that FinCore has APIs but not the things platforms in this field actually have.
This document is the evidence for that: what exists here, what the field has, and what this branch
changed. It is written from the code, not from memory, and each claim about the field carries the
page it came from.

Date: 2027-01-02, on `feat/fintech-core`, against `main` at `51e7d99`.

## 1. What FinCore had

Verified by reading the source and running the suites locally (PostgreSQL 16, .NET 11.0.101):
48 unit tests and 24 integration tests, all green, before any change on this branch.

| Area | What was there | Where |
| --- | --- | --- |
| Money | `long` minor units + currency, `Money` value object that refuses to mix currencies | `src/FinCore.Domain/Money.cs` |
| Ledger | `JournalEntry` + `LedgerLine`, `EnsureBalanced()` before the database sees anything | `src/FinCore.Domain/JournalEntry.cs` |
| Balance | stored as a cache, `BalanceAfterMinor` on every line, recomputed by an integrity endpoint | `Account.cs`, `AdminService.CheckIntegrityAsync` |
| Concurrency | `SELECT … FOR UPDATE` in id order, `Version` as a concurrency token, `CHECK` constraints | `LedgerService.LockAccountsAsync`, `LedgerConfigurations` |
| Idempotency | `Idempotency-Key` required, unique per user, payload hash, replay answers 200 | `LedgerService.ExecuteAsync` |
| Auth | 15-minute JWT, rotating refresh tokens in families, roles `Customer`/`Admin` | `AuthService`, `TokenService` |
| Statements | keyset-paginated lines per wallet | `AccountService.StatementAsync` |
| Ops | RFC 7807 errors, correlation id, rate limiting, health checks, OpenAPI + Scalar | `src/FinCore.Api/Common`, `Program.cs` |
| Delivery | Dockerfile, docker compose, four CI jobs, a live deployment | `.github/workflows/ci.yml` |

That is a solid ledger. What it was not is a platform: there was no way to undo a posting, and no
way for anything outside the process to learn that a posting happened.

## 2. What the field has that FinCore did not

### 2.1 Transaction lifecycle and reversals

Modern Treasury's ledger gives every transaction a status - `pending`, `posted` or `archived` - and
says plainly that once a transaction is `posted` it is immutable, and that "in order to undo the
effect of a `posted` Ledger Transaction, you will need to write a second reversing" transaction
(<https://docs.moderntreasury.com/ledgers/docs/transaction-status-and-balances>).

FinCore had the immutable part and none of the rest: an entry existed and that was the end of its
story. A transfer sent to the wrong wallet could not be undone through the API at all.

**Added on this branch:** `JournalStatus` (`Posted`/`Reversed`), `JournalKind.Reversal`,
`POST /api/v1/transfers/{reference}/reverse`, and the links both ways between a posting and its
reversal. The reversal is the mirror image, fees included, and it is a journal entry like any
other, so the original keeps every line.

**Not added, deliberately:** `pending`. A pending state means money is committed before it is
settled, which needs an asynchronous settlement step (a provider, a queue, a reconciliation job).
FinCore is synchronous: an entry that exists has already moved the money. Pretending otherwise
would be the exact failure this project was built to avoid - a row that records intent rather than
effect.

### 2.2 Refunds

Stripe's refunds draw on the account's available balance, and a refund fails with
`insufficient_funds` when that balance cannot cover it
(<https://docs.stripe.com/refunds>). One detail worth copying and one worth refusing: a card refund
does **not** return the acquirer's processing fee, because that fee was already spent with the
network. FinCore's fee is a platform fee credited to a fee account inside the same ledger, so
reversing it is correct here - the money never left the system.

**Added:** a reversal can fail with `insufficient-funds` when the receiver already spent the money,
and the test suite proves it (`A_reversal_fails_when_the_receiver_already_spent_the_money`).

### 2.3 Events and webhooks

Every payment platform pushes events. Stripe's contract is a registered, publicly accessible HTTPS
URL receiving a JSON payload, with several event types on one endpoint
(<https://docs.stripe.com/webhooks>). Two properties matter more than the endpoint itself: the
payload is signed so the receiver can tell a real delivery from a forged one, and delivery is
retried, because a receiver being down for a minute is normal.

FinCore had no outbound event at all: the only way to know a transfer happened was to poll a
statement.

**Added:** an outbox written in the same transaction as the posting, signed delivery
(`X-FinCore-Signature: t=…,v1=…`, HMAC-SHA256 over `t.body`), retries backing off over about nine
hours, a delivery log per attempt, a manual redeliver, and endpoint management with the signing
secret shown once.

### 2.4 Everything else that is still missing

| Gap | Why it matters | What it needs |
| --- | --- | --- |
| **Customer + KYC** | Real platforms onboard a legal entity, verify it, and gate limits on the verification tier. FinCore's `User` is a login, not a customer. | A `Customer` entity, a verification state machine, document handling, and a decision about which provider - a design change, not a patch |
| **API keys, scopes, test/live modes** | A server-to-server client should not sign in with a user's password and a 15-minute JWT. Stripe splits publishable and secret keys and lets you restrict what a key can do. | A key entity with hashed secrets, scopes, rotation, and a live/test split |
| **Limits** | Per-transaction, daily and monthly ceilings, tied to KYC tier. | A policy object plus a counter that is safe under concurrency |
| **Fee schedules** | One flat fee from configuration today; real pricing is per currency, per kind, sometimes tiered, and always shown as a breakdown. | A fee policy model; the posting already supports a third line |
| **Statements as documents** | CSV/PDF period statements, and a daily reconciliation report against the settlement account. | A renderer and a report job |
| **Disputes** | Chargebacks with evidence and deadlines. | Needs a provider relationship first |
| **Metrics and tracing** | Logs only. No Prometheus, no OpenTelemetry. | An exporter and a dashboard |

## 3. What changed on `feat/fintech-core`

| Commit | What it does |
| --- | --- |
| `Ledger: a posting has a status, and a reversal undoes one` | status + reversal + `GET /api/v1/transactions` |
| `Webhooks: signed events, an outbox, and a dispatcher that retries` | events, signatures, retries, delivery log, endpoint management |
| `Accounts: find a wallet by code or email, and preview a transfer's cost` | `GET /api/v1/accounts/lookup`, `POST /api/v1/transfers/preview` |
| `Admin: an audit trail for the actions that change money and access` | an append-only record of operator actions, `GET /api/v1/admin/audit-log` |

The audit trail closed one of the gaps below: it was the cheapest of them and the one that makes
every other operator action accountable. The customer/KYC and API-key gaps were left alone on
purpose - both change the shape of the API, and that is a decision rather than a patch.

Both are additive: no existing endpoint changed shape, no existing test changed meaning. The
schema moves forward with two migrations, and the status column backfills existing rows as
`Posted`, which is what an existing entry is.

Test counts on the branch: **97 unit** and **59 integration** (from 48 and 24), all green against a
real PostgreSQL, and green in CI on every commit.

## 4. The decision left to Ahmed

The gaps in §2.4 are not equally urgent, and two of them change the shape of the API rather than
adding to it:

1. **Customer + KYC.** Adding a customer entity means deciding what a `User` is, whether an account
   belongs to a user or a customer, and whether existing wallets migrate. That is a design
   conversation, not a commit.
2. **API keys.** A second authentication scheme changes every endpoint's authorisation story. Worth
   doing, but it should be chosen deliberately.

The rest - limits, fee schedules, statements as documents, metrics - are additive and can follow
without a decision.
