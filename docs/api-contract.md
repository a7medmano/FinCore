# API contract

Base URL: `https://fincore.tryasp.net` · API reference: `/scalar/v1` · OpenAPI document:
`/openapi/v1.json`

All request and response bodies are `application/json`. Errors are `application/problem+json`.
Money is an integer in the currency's minor unit; `125000` is 1,250.00 EGP.

## 1. Authentication

| Method | Path | Auth | Purpose |
| --- | --- | --- | --- |
| POST | `/api/v1/auth/register` | — | Create a customer, returns tokens (201) |
| POST | `/api/v1/auth/login` | — | Exchange credentials for tokens (200) |
| POST | `/api/v1/auth/refresh` | — | Rotate a refresh token (200) |
| POST | `/api/v1/auth/logout` | — | Revoke the session (204) |
| GET | `/api/v1/auth/me` | Bearer | Read the current user (200) |

```json
POST /api/v1/auth/register
{"email":"demo@fincore.dev","password":"Str0ng-Passw0rd!","fullName":"Demo Customer"}

201
{
  "accessToken": "eyJhbGciOiJIUzI1NiIs…",
  "refreshToken": "Yk3…",
  "tokenType": "Bearer",
  "expiresIn": 900,
  "user": {"id":"01a2…","email":"demo@fincore.dev","fullName":"Demo Customer","role":"Customer","createdAt":"2026-12-28T17:36:00+00:00"}
}
```

`expiresIn` is seconds. The access token carries `sub`, `email`, `role` and `fullName`.

**Refresh rotation.** Every refresh returns a new refresh token and revokes the presented one.
Presenting a revoked token revokes the entire family and answers `401 invalid-token`: a stolen
token is contained at the cost of one sign-in.

## 2. Wallets

| Method | Path | Auth | Purpose |
| --- | --- | --- | --- |
| POST | `/api/v1/accounts` | Bearer | Open a wallet in a currency (201) |
| GET | `/api/v1/accounts` | Bearer | List your wallets (200) |
| GET | `/api/v1/accounts/lookup` | Bearer | Find a wallet by code or by its owner's email (200) |
| GET | `/api/v1/accounts/{accountId}` | Bearer | Read one wallet (200) |
| GET | `/api/v1/accounts/{accountId}/statement` | Bearer | Page through its ledger lines (200) |

Opening a currency twice returns the wallet that already exists, with the same id: the endpoint is
idempotent by construction, and a partial unique index enforces one open wallet per currency per
customer.

```json
POST /api/v1/accounts   {"currency":"EGP"}

201
{"id":"01a2bdb8-…","code":"ACC-EGP-099334","currency":"EGP","balanceMinor":2375000,
 "balance":"23750.00","status":"Active","createdAt":"2026-12-28T16:40:00+00:00"}
```

`balanceMinor` is the number to compute with; `balance` is the same amount formatted for display.

**Statement** returns newest first, keyset-paginated on the line id:

```json
GET /api/v1/accounts/{id}/statement?limit=2&before=01a2…

200
{
  "accountId":"01a2…","code":"ACC-EGP-099334","currency":"EGP","balanceMinor":2364750,
  "items":[
    {"lineId":"01a2…","reference":"TRF-20261228-00805DA5","kind":"Transfer","direction":"Debit",
     "amountMinor":10000,"balanceAfterMinor":2364750,"description":"live check","createdAt":"2026-12-28T17:36:48+00:00"},
    {"lineId":"01a2…","reference":"DEP-20261228-F7501916","kind":"Deposit","direction":"Credit",
     "amountMinor":2500000,"balanceAfterMinor":2500000,"description":"Opening balance","createdAt":"2026-12-28T16:40:02+00:00"}
  ],
  "nextCursor": null
}
```

`limit` is 1–100 (default 20). `nextCursor` is the `lineId` to pass as `before` for the next page;
`null` means the statement is exhausted.

### Finding the wallet to send to

A person knows their friend's email, not a UUID. `GET /api/v1/accounts/lookup` takes **exactly one**
of `code` or `email`, both exact matches, and answers with the wallets it found:

```json
GET /api/v1/accounts/lookup?email=sara@fincore.dev

200
{"wallets":[
  {"accountId":"01a2…","code":"ACC-EGP-099334","currency":"EGP","ownerName":"Sara Hassan","isSelf":false},
  {"accountId":"01a3…","code":"ACC-USD-772011","currency":"USD","ownerName":"Sara Hassan","isSelf":false}
]}
```

- `accountId` is included because it is what `POST /api/v1/transfers` takes. **No balance is
  returned**: how much someone holds is their business, not the sender's.
- An email can own one wallet per currency, so the answer is a list.
- System accounts (settlement, fees) are never findable.
- No code or email: `400 validation-failed`. Both: the same. Nothing found: `404 not-found`.
- The lookup is exact-match on purpose. There is no partial search and no "list customers" call:
  that would turn a wallet into a directory.

## 3. Transfers

| Method | Path | Auth | Purpose |
| --- | --- | --- | --- |
| POST | `/api/v1/transfers/preview` | Bearer | What a transfer would cost, without moving anything (200) |
| POST | `/api/v1/transfers` | Bearer + `Idempotency-Key` | Move money between two wallets (201 new, 200 replay) |
| GET | `/api/v1/transfers/{reference}` | Bearer | Read one posting with every line (200) |
| POST | `/api/v1/transfers/{reference}/reverse` | Bearer + `Idempotency-Key` | Undo a posting (201 new, 200 replay) |
| GET | `/api/v1/transactions` | Bearer | Your own postings, newest first, with filters (200) |

```json
POST /api/v1/transfers
Idempotency-Key: live-1798479401
{"fromAccountId":"01a2bdb8-…","toAccountId":"01a2bdb9-…","amountMinor":10000,"currency":"EGP","description":"live check"}

201
{"reference":"TRF-20261228-00805DA5","kind":"Transfer","fromAccountId":"01a2bdb8-…",
 "toAccountId":"01a2bdb9-…","amountMinor":10000,"feeMinor":250,"currency":"EGP",
 "description":"live check","createdAt":"2026-12-28T17:36:48.2294539+00:00","replayed":false}
```

- **The key is required.** Without it: `400 idempotency-key-required`.
- **The same key with the same body** answers `200` with `replayed: true` and moves nothing.
- **The same key with a different body** answers `409 idempotency-key-reuse`.
- **The fee** is flat per transfer and configured on the host (`Ledger:TransferFeeMinor`, 250 in
  the deployed demo). The sender pays `amount + fee`; the receiver gets `amount`; the fee account
  keeps the difference. All three lines are one balanced entry.

`GET /api/v1/transfers/{reference}` returns the posting as written:

```json
{"reference":"TRF-20261228-00805DA5","kind":"Transfer","description":"live check",
 "createdAt":"2026-12-28T17:36:48+00:00",
 "lines":[
   {"accountId":"01a2bdb8-…","direction":"Debit","amountMinor":10250,"balanceAfterMinor":2364750,"currency":"EGP"},
   {"accountId":"01a2bdb9-…","direction":"Credit","amountMinor":10000,"balanceAfterMinor":10000,"currency":"EGP"},
   {"accountId":"01a2…","direction":"Credit","amountMinor":250,"balanceAfterMinor":250,"currency":"EGP"}
 ]}
```

### Preview

Before sending, a client needs the total. `POST /api/v1/transfers/preview` takes the same body as a
transfer and answers with the arithmetic, without moving anything:

```json
POST /api/v1/transfers/preview
{"fromAccountId":"01a2…","toAccountId":"01a3…","amountMinor":10000,"currency":"EGP"}

200
{"fromAccountId":"01a2…","toAccountId":"01a3…","fromCode":"ACC-EGP-099334","toCode":"ACC-EGP-551207",
 "toOwnerName":"Sara Hassan","amountMinor":10000,"feeMinor":250,"totalMinor":10250,
 "currency":"EGP","fromBalanceMinor":2375000,"sufficientFunds":true}
```

- `totalMinor` is `amountMinor + feeMinor`: what actually leaves the wallet.
- `sufficientFunds` is a comparison against the balance at the moment of the call, **not a
  reservation**. Nothing is held and nothing is locked, so the transfer itself can still answer
  `409 insufficient-funds` if the balance moves in between. A client should show the total and let
  the transfer be the authority.
- Insufficient funds is a `200` with `sufficientFunds: false`, because "you are 150 short" is the
  useful thing to show. Everything else the transfer would refuse - a frozen wallet, mixed
  currencies, someone else's wallet - is refused here with the same code.
- No `Idempotency-Key` is needed: a read has nothing to make idempotent.

### Reversals

A posting is never deleted or edited. A reversal writes its mirror image - the same accounts, the
same amounts, the opposite directions, fees included - and marks the original `Reversed`, with a
link in both directions. That is the only kind of correction that leaves an audit trail.

```json
POST /api/v1/transfers/TRF-20261228-00805DA5/reverse
Idempotency-Key: refund-1798479401
{"reason": "sent to the wrong wallet"}

201
{"reference":"REV-20270102-4B2C1A09","reverses":"TRF-20261228-00805DA5","amountMinor":10250,
 "currency":"EGP","status":"Posted","createdAt":"2027-01-02T12:00:00+00:00","replayed":false}
```

- `amountMinor` is the total the reversal moved: the original's debit total, fee included.
- The same key with the same reference replays (`200`, `replayed: true`); the same key with a
  different reference is `409 idempotency-key-reuse`.
- Reversing twice, or reversing a reversal, is `409 entry-not-reversible`.
- A reversal can fail with `409 insufficient-funds`: a receiver who already spent the money cannot
  be debited for it. Nothing moves, and the original stays `Posted`.

### The transaction feed

`GET /api/v1/transactions?accountId=&kind=&status=&from=&to=&limit=&before=`

Every posting that belongs to the caller, newest first, keyset-paginated on the id. `kind` is one of
`Transfer`, `Deposit`, `Withdrawal`, `Adjustment`, `Reversal`; `status` is `Posted` or `Reversed`. An
unknown value is a `400`, not a silently ignored filter. Each row carries `reversalOf` and
`reversedBy` as references, and `amountMinor` is the size of the posting (its debit total).

## 4. Sandbox funding

| Method | Path | Auth | Purpose |
| --- | --- | --- | --- |
| POST | `/api/v1/accounts/{accountId}/deposits` | Bearer + `X-Sandbox-Secret` | Fund a wallet (201) |
| POST | `/api/v1/accounts/{accountId}/withdrawals` | Bearer + `X-Sandbox-Secret` | Send money out (201) |

These stand in for a payment provider. The secret is compared in constant time, and when it is not
configured the endpoints are unavailable rather than open. `Idempotency-Key` is honoured here too.

```json
POST /api/v1/accounts/{id}/deposits
X-Sandbox-Secret: …
{"amountMinor":250000}

201 {"reference":"DEP-20261228-F7501916","amountMinor":250000,"replayed":false}
```

## 5. Admin

| Method | Path | Auth | Purpose |
| --- | --- | --- | --- |
| GET | `/api/v1/admin/accounts` | Bearer + Admin | Every wallet with its owner; `email`, `currency`, `page`, `pageSize` |
| POST | `/api/v1/admin/accounts/{id}/freeze` | Bearer + Admin | Stop an account moving money |
| POST | `/api/v1/admin/accounts/{id}/unfreeze` | Bearer + Admin | Let it move again |
| GET | `/api/v1/admin/ledger/integrity` | Bearer + Admin | Recompute every balance from the ledger |
| GET | `/api/v1/admin/audit-log` | Bearer + Admin | Who did what: operator actions, newest first |

A frozen account answers `409 account-not-active` on any debit or credit. System accounts cannot be
frozen (`403 forbidden`): that would stop deposits for every customer at once.

The integrity report, from the deployed database:

```json
{"isConsistent":true,"accountsChecked":7,"journalEntriesChecked":4,
 "sumOfAllBalancesMinor":0,"driftedAccounts":[],"unbalancedEntries":[],
 "checkedAt":"2026-12-28T17:39:00+00:00"}
```

`sumOfAllBalancesMinor` is zero because every posting has two sides: what the customers hold is
exactly what the settlement account owes the outside world.

### The audit log

`GET /api/v1/admin/audit-log?action=&actorUserId=&targetId=&from=&to=&page=&pageSize=`

Every operator action that changes something is recorded by the same save that changed it, so the
record cannot be skipped and a rolled-back action leaves none behind. There is no endpoint to edit
or delete an entry: a trail that can be rewritten answers a different question than the one it was
written for.

```json
GET /api/v1/admin/audit-log?action=account.frozen&targetId=ACC-EGP-099334

200
{"items":[{"id":"01a4…","actorUserId":"01a2…","actorEmail":"admin@fincore.dev",
 "action":"account.frozen","targetType":"account","targetId":"ACC-EGP-099334",
 "summary":"Wallet ACC-EGP-099334 (EGP) was frozen by an operator.",
 "correlationId":"0HN7…","createdAt":"2027-01-02T12:00:00+00:00"}],
 "page":1,"pageSize":20,"totalItems":1,"totalPages":1}
```

Actions recorded today: `account.frozen`, `account.unfrozen`, `transfer.reversed`,
`webhook.created`, `webhook.deleted`, `webhook.secret-rotated`. `targetId` is the public
identifier - an account code, a posting reference, a webhook URL - not a row id, so an operator can
search with what they already have. An unknown `action` returns an empty page, never everything.

## 6. Health

| Path | Answers |
| --- | --- |
| `/health/live` | Is the process alive? Touches nothing. |
| `/health/ready` | Can it reach the database? A real round trip. |

## 7. Errors

Every error is `application/problem+json`:

```json
{"type":"urn:fincore:error:insufficient-funds","title":"Insufficient funds","status":409,
 "detail":"The source account does not hold enough for this amount and the fee.",
 "instance":"/api/v1/transfers","traceId":"0HN…","code":"insufficient-funds"}
```

| Code | Status | When |
| --- | --- | --- |
| `validation-failed` | 400 | A field is missing or malformed |
| `invalid-credentials` | 401 | Wrong password, or no such user (the same answer for both) |
| `unauthorized` / `token-expired` | 401 | No token, or an expired one |
| `invalid-token` | 401 | Refresh token unknown, revoked, reused, or expired |
| `forbidden` | 403 | Authenticated, not allowed (admin route, or a system account change) |
| `not-found` | 404 | No such resource, **or one that is not yours** |
| `duplicate-email` | 409 | Registration on an existing address |
| `insufficient-funds` | 409 | Balance cannot cover `amount + fee` |
| `currency-mismatch` | 409 | Both accounts and the amount must share a currency |
| `account-not-active` | 409 | Frozen or closed account |
| `same-account` | 400 | Source and destination are the same wallet |
| `invalid-amount` | 400 | Zero or negative amount |
| `idempotency-key-required` | 400 | Missing `Idempotency-Key` on a transfer |
| `idempotency-key-reuse` | 409 | Same key, different request |
| `concurrent-update` | 409 | The row changed under the request; retry with the same key |
| `invalid-sandbox-secret` | 401 | Missing or wrong `X-Sandbox-Secret` |
| `unbalanced-entry` | 409 | The posting was refused because its sides did not match |
| `entry-not-reversible` | 409 | The posting is already reversed, or is a reversal |
| `too-many-webhooks` | 409 | The endpoint cap for this account is reached |
| `service-unavailable` | 503 | A system account is missing |
| `internal` | 500 | Unexpected; quote the `traceId` |

A request for someone else's wallet answers `404`, not `403`: a 403 would confirm that the id
exists, which is an enumeration oracle.

## 7. Webhooks

| Method | Path | Auth | Purpose |
| --- | --- | --- | --- |
| POST | `/api/v1/webhooks` | Bearer | Register a receiver; the signing secret is in the response (201) |
| GET | `/api/v1/webhooks` | Bearer | List your receivers (never their secrets) |
| DELETE | `/api/v1/webhooks/{id}` | Bearer | Stop delivering to it (204) |
| POST | `/api/v1/webhooks/{id}/rotate-secret` | Bearer | Replace the secret, return the new one (200) |
| GET | `/api/v1/webhook-events` | Bearer | Your events with their delivery state |
| GET | `/api/v1/webhook-events/{id}/deliveries` | Bearer | Every attempt, with the status code |
| POST | `/api/v1/webhook-events/{id}/redeliver` | Bearer | Put an event back in the queue (202) |

```json
POST /api/v1/webhooks
{"url":"https://example.com/hooks","description":"orders","eventTypes":["transfer.posted"]}

201
{"id":"01a3…","url":"https://example.com/hooks","description":"orders",
 "eventTypes":["transfer.posted"],"status":"Active","createdAt":"2027-01-02T12:00:00+00:00",
 "secret":"whsec_9f2c…"}
```

- `eventTypes` takes one or more of `transfer.posted`, `deposit.posted`, `withdrawal.posted`,
  `transfer.reversed`, `account.frozen`, `account.unfrozen`, or `"*"`. An unknown type is a `400`.
- The URL must be absolute `http`/`https` and must not resolve to a loopback, private, link-local or
  metadata address. `http://169.254.169.254/…` is refused.
- **The secret is returned once.** It is not in the list response; rotate it if it is lost.

A delivery is a `POST` with the payload as the body and these headers:

| Header | Meaning |
| --- | --- |
| `X-FinCore-Signature` | `t=<unix seconds>,v1=<hex hmac-sha256 of "t.body">` |
| `X-FinCore-Event-Id` | the event id, stable across retries and replays |
| `X-FinCore-Event-Type` | e.g. `transfer.posted` |
| `X-FinCore-Delivery-Attempt` | 1 for the first attempt |

Verify by recomputing the HMAC over `"<t>.<raw body>"` with the signing secret, comparing in constant
time, and rejecting a `t` more than five minutes from your clock. Delivery is **at-least-once**:
dedupe on `X-FinCore-Event-Id`, never on the body.

Any `2xx` is success. Anything else is retried after 1m, 5m, 30m, 2h, 6h; after the fifth failure
the event is `Failed` and keeps the last error, and `redeliver` puts it back in the queue.

## 8. Rules a client can rely on

1. A `201` on a transfer means money moved. A `200` with `replayed: true` means it had already
   moved, and nothing changed.
2. Amounts are integers in minor units; never parse them into a float.
3. `balanceAfterMinor` on a statement line is the balance immediately after that line, so a
   statement can be verified without replaying the whole history.
4. The sum of all balances in the system is zero. If it is not, `admin/ledger/integrity` says which
   account drifted.
5. A reversal never deletes anything: the original stays, marked `Reversed`, and the two entries
   point at each other.
6. A webhook is delivered at least once and carries an id to dedupe on.
7. A preview is an estimate at the instant it was asked. The transfer is the authority; only its
   `201` means money moved.
