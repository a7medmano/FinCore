# Architecture

FinCore is one deployable process and one database. There is no message broker, no cache and no
second service, because the interesting problem here is not distribution: it is that two requests
arriving in the same millisecond must not both spend the same money.

This document records the decisions that shape the code, what was rejected, and what each choice
costs. The rules themselves are in [api-contract.md](api-contract.md); the reading order for a new
maintainer is [read-first.md](read-first.md).

## The shape

```
FinCore.Api            endpoints, contracts, application services   (depends on Infrastructure)
FinCore.Infrastructure EF Core model, security, persistence        (depends on Domain)
FinCore.Domain         entities and rules, no framework references (depends on nothing)
FinCore.Migrations.PostgreSql   the schema history
```

Dependencies point inward. `FinCore.Domain` has no package references at all, so a `using
Microsoft.*` in it is a build error rather than a code review comment.

---

## D1. Money is an integer in minor units, with its currency attached

**Context.** `decimal` is right for accounting, `double` is wrong for money, and both are
avoidable. Most of the bugs that make a ledger quietly wrong start with a float.

**Decision.** Every amount is a `long` in the currency's minor unit (piastres, cents). The API
takes and returns `amountMinor: 125000` for 1,250.00 EGP, and the display string is a separate
field. `Money` in the domain is a value object that refuses to add two different currencies.

**Cost.** A client must know the exponent of the currency it is sending. For EGP and USD that is
two, and the contract says so once; the alternative is trusting every client to format decimals
correctly, which is worse.

## D2. The balance is a cache of the ledger, and the ledger is the truth

**Context.** Computing a balance from `SUM(credits) - SUM(debits)` on every read is correct and
becomes the slowest query in the system as soon as a statement has a few thousand lines.

**Decision.** `Accounts.BalanceMinor` is stored. It is written only in the same transaction as the
ledger lines that explain it, and every line records `BalanceAfterMinor`. A statement is then a
single indexed read instead of a running sum.

**The risk this creates.** A cache that drifts from its source is a lie. That is why
`GET /api/v1/admin/ledger/integrity` exists: it recomputes every balance from the lines and reports
each account where the two disagree. On the deployed database it answers
`isConsistent: true, accountsChecked: 7, sumOfAllBalancesMinor: 0`.

## D3. Every posting is a balanced journal entry

**Context.** The usual failure of a "transactions" table is that it records intent rather than
effect: a row saying "transfer 500" that a background job may or may not have applied.

**Decision.** Money only moves through `JournalEntry`. The entry owns its lines, and `Post()` is
the only thing that touches an account balance: it moves the account and records the resulting
balance on the line. `EnsureBalanced()` then refuses the entry unless debits equal credits.

A transfer with a fee is one entry with three lines: debit the sender `amount + fee`, credit the
receiver `amount`, credit the fee account `fee`. Still balanced, still atomic.

**Cost.** A simple deposit needs two lines and a system account to balance against. That is the
price of the invariant, and it is worth paying: the sum of every balance in the system is zero, and
the integrity endpoint can assert it.

## D4. Concurrency: `SELECT … FOR UPDATE` in a deterministic order

**Context.** Two withdrawals of 800 from a balance of 1,000. Both read 1,000, both decide 800 is
available, both write 200. Money was created. An optimistic retry loop would also be correct, but
under contention it turns a queue into a storm of retries.

**Decision.** The transfer path opens a transaction, locks every account it will touch with
`SELECT 1 FROM "Accounts" WHERE "Id" = ANY(...) ORDER BY "Id" FOR UPDATE`, and only then reads the
balances. The `ORDER BY` is the part that matters: two transfers in opposite directions take the
same locks in the same order, so they queue instead of deadlocking.

The `Version` column is a concurrency token as well, so an update that somehow escapes the lock
raises `DbUpdateConcurrencyException` and answers 409 instead of overwriting.

**Cost.** Writers to the same account serialise. For a wallet that is the correct behaviour, not a
limitation.

**Evidence.** The integration suite fires 30 transfers of 100 at a wallet holding 1,000: exactly 10
are accepted, 20 are refused with `insufficient-funds`, the sender ends at 0 and the receiver at
1,000.

## D5. Idempotency is a database constraint, not a hope

**Context.** A client times out after the server committed. It retries. The customer pays twice.

**Decision.** `POST /api/v1/transfers` requires an `Idempotency-Key` header. `(UserId,
IdempotencyKey)` is a partial unique index, so the database itself decides which of two racing
requests wins. The loser rolls back and answers with the winner's entry: `200` with
`replayed: true`, not a second debit.

The entry stores a hash of the request that produced it. The same key with a different body is a
client bug, and answers `409 idempotency-key-reuse` rather than pretending to replay something
that never happened.

**Cost.** A key is scoped per user and never expires; a client that reuses keys forever will
eventually collide with itself. Documented in the contract.

## D6. A system account may go negative; a customer account may not

**Context.** Deposits need a counterparty. The settlement account is that counterparty, and it is
the mirror of the outside world: money entering the system debits it.

**Decision.** `IsSystem` accounts are exempt from the non-negative rule, in the domain and in the
`CHECK` constraint (`"IsSystem" OR "BalanceMinor" >= 0`). Customer accounts are not, in either
place. This is what keeps the sum of every balance at exactly zero.

**Cost.** A bug that debits a system account without a matching credit would show up as an
unbalanced entry in the integrity report rather than as a constraint violation. That is a
reasonable trade: the report is checked on every deployment.

## D7. Refresh tokens rotate in families

**Decision.** An access token is a 15-minute JWT. A refresh token is opaque, stored only as a
SHA-256 hash, single-use, and belongs to a family. Presenting an already-rotated token is treated
as theft: the whole family is revoked, so the attacker's copy stops working and the real user signs
in again.

**Cost.** A client that loses a response in flight must sign in again. Correct for a financial API.

## D8. Postgres only

**Context.** A second provider doubles the schema surface (two migration sets, two dialects) for a
project whose point is the ledger, not portability.

**Decision.** Npgsql and PostgreSQL only, with the partial unique indexes, `CHECK` constraints and
`FOR UPDATE` written for it. `Provider` is not a configuration switch; there is nothing to switch.

## D9. Errors are RFC 7807 with a stable code

**Decision.** Every failure is `application/problem+json` with a `code` such as
`insufficient-funds`, a `traceId`, and a `type` of `urn:fincore:error:<code>`. Clients branch on the
code, never on the English sentence. 401 and 403 are written by the JWT handler in the same shape,
because a client that switches on the content type should not have to special-case authentication.

## D10. Health checks answer two different questions

`/health/live` touches nothing: a database outage must not cause a container restart loop.
`/health/ready` runs a real round trip (`CanConnectAsync`) because an instance that cannot reach
its database should not receive traffic.

---

## The transfer path, in order

```
POST /api/v1/transfers   (Idempotency-Key required)
  ├─ validate the body (amount > 0, currency shape, ids present)
  ├─ BEGIN
  │   ├─ key already used?  → replay the entry (200) or refuse a different body (409)
  │   ├─ resolve the fee account for the currency
  │   ├─ SELECT … FOR UPDATE on (sender, receiver, fee) ORDER BY Id
  │   ├─ ownership, currency and status checks  (someone else's account is a 404, not a 403)
  │   ├─ post the lines: sender -amount-fee, receiver +amount, fee +fee
  │   ├─ EnsureBalanced()
  │   └─ INSERT the entry + lines, UPDATE the balances, COMMIT
  └─ 201 with the reference, or 200 with replayed: true
```

Everything that can refuse the transfer happens before a single row is written, and the whole
sequence is one transaction. A crash between the balance update and the line insert is not a state
this system can reach.

## What is deliberately not here

- **No microservices.** One process, one database, one transaction. Splitting the ledger across
  services would replace an ACID guarantee with a saga, for a project with one writer.
- **No event sourcing.** The journal is already an append-only record; a full event store would add
  projections and replays without answering a question this system has.
- **No CQRS split.** Reads and writes are the same model at this scale, and the statement endpoint
  is a projection over lines, which is where the split would have gone anyway.
- **No distributed cache.** The balance is the cache, and it is in the database that owns it.
