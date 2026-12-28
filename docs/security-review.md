# Security review

A review of the code as it is, not of what it might become. Each item says what was checked, what
was found, and what was deliberately left out of scope. The date of this review is the last commit
that touched this file.

## 1. Authentication

- **Passwords** are hashed with ASP.NET Core Identity's PBKDF2-HMAC-SHA256 (100,000 iterations, a
  per-password random salt, a versioned format so the parameters can be raised later). No plaintext
  password is logged, stored or returned anywhere.
- **Access tokens** are HS256 JWTs with a 15-minute lifetime, signed with a key that only exists in
  the host's environment (`Jwt__SigningKey`, at least 32 characters, enforced at startup in
  production).
- **Refresh tokens** are 256-bit opaque values, stored only as a SHA-256 hash, single-use, and
  grouped into families. Reuse of a rotated token revokes the whole family.
- **Inbound claim mapping is off** (`MapInboundClaims = false`) and the role claim is read as
  `role`. This is not cosmetic: with the default mapping the claim is rewritten to a WS-Federation
  URI and every `RequireRole("Admin")` silently fails open with a 403 that looks like a bug.
- **Login does not distinguish** a wrong password from an unknown address: the same 401 and the same
  `invalid-credentials` code for both.

## 2. Authorisation

- Every wallet route filters by the authenticated user id at the query level, not after loading.
- A wallet that belongs to someone else answers **404**, not 403. A 403 would confirm that the id
  exists.
- Admin routes require the `Admin` role. The role is granted by the seeder or by direct database
  change; there is no API that promotes a user, so a compromised customer token cannot escalate.
- System accounts (settlement, fees) cannot be frozen or unfrozen through the admin routes:
  `403 forbidden`. Freezing the settlement account would stop deposits for every customer at once.

## 3. The ledger's own integrity

- Debits must equal credits inside a journal entry, checked in the domain before the database sees
  the entry.
- A customer balance cannot go below zero: enforced in `Account.Debit`, and again as a `CHECK`
  constraint (`"IsSystem" OR "BalanceMinor" >= 0`) so a service-layer bug cannot mint money.
- An amount must be positive: enforced in the domain and by a `CHECK` on the ledger line.
- `GET /api/v1/admin/ledger/integrity` recomputes every balance from the lines, reports any account
  where the stored balance disagrees, lists any entry whose sides do not match, and asserts that the
  sum of every balance is zero. On the deployed database it reports `isConsistent: true`.

## 4. Replay and duplicate writes

- `POST /api/v1/transfers` requires `Idempotency-Key`. Uniqueness is `(UserId, IdempotencyKey)`, a
  partial unique index, so the database arbitrates races rather than the application.
- The stored payload hash makes "same key, different body" a `409` instead of a silent wrong replay.
- Deposits and withdrawals honour the same header.

## 5. Input handling

- Every request body is validated with DataAnnotations before it reaches a service; the failure
  becomes a 400 with a per-field `errors` map.
- EF Core parameterises every query. The two hand-written SQL statements (the integrity report) use
  fixed text with no interpolated user input.
- Enums travel as strings, and an unknown value is a 400 (`validation-failed`) rather than a 500.
- Pagination is clamped (1–100) so a hostile `limit` cannot ask for the whole table.

## 6. Abuse and availability

- Three named rate limits: `auth` (10/min per address), `write` (60/min), `read` (300/min). The
  limits are read from configuration per request, so a test host or an environment can change them
  without a rebuild.
- `X-Forwarded-For` is honoured only from configured proxies. With none configured the header is
  ignored, so a client cannot spoof its address to escape the limiter.
- The sandbox funding endpoints are gated by `X-Sandbox-Secret`, compared with
  `CryptographicOperations.FixedTimeEquals`. When the secret is not configured those endpoints are
  unavailable rather than open.

## 7. Error handling and leakage

- Unhandled exceptions become a 500 problem document with a `traceId` and no stack trace, SQL text
  or connection string. The details go to the log.
- 401 and 403 are written by the JWT handler in the same problem-details shape, including a `code`,
  so a client never has to guess why a request failed.
- The health endpoints report a status and a duration. They do not echo the connection string.

## 8. Transport and hosting

- HTTPS is terminated at the host with a Let's Encrypt certificate (`*.tryasp.net`, valid
  2026-12-04 → 2027-03-04). HSTS is sent outside development.
- The container image runs as a non-root user (uid 64198) and the SDK never reaches the runtime
  image.
- Secrets live in the host's environment variables, never in the repository. `.env` is gitignored;
  `.env.example` carries placeholders only.

## 9. Dependencies

- EF Core 10.0.16, Npgsql 10.0.4, `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.16,
  Scalar 3.6.0, xUnit 2.9.3. Versions are pinned in the project files; there is no floating range.
- `dotnet list package --vulnerable` is part of the release checklist below.

## 10. Deliberately out of scope

These are real concerns for a production financial system and are **not** implemented here. They
are listed so nobody assumes otherwise:

- **KYC / identity verification.** Anyone can register with an email address.
- **PCI-DSS.** No card data is accepted, stored or transmitted; the "payment" endpoints are a
  sandbox that moves ledger entries.
- **Multi-tenancy.** Every user sees their own wallets only; there is no organisation model.
- **Audit log of admin actions.** Freeze/unfreeze is not recorded as an event beyond the row's
  `UpdatedAt`.
- **Distributed tracing and alerting.** A `traceId` exists on every response; nothing ships it to a
  collector.
- **Backups.** The free hosting plan makes no guarantee; the demo database holds seeded data only.

## Release checklist

```
dotnet build FinCore.sln -c Release -warnaserror
dotnet test tests/FinCore.Tests -c Release --filter Category=Unit
TEST_DATABASE_CONNECTION=… dotnet test tests/FinCore.Tests -c Release --filter Category=Integration
dotnet list package --vulnerable --include-transitive
curl -s https://fincore.tryasp.net/health/ready
curl -s -H "Authorization: Bearer $ADMIN" https://fincore.tryasp.net/api/v1/admin/ledger/integrity
```
