using System.Security.Cryptography;
using System.Text;
using FinCore.Api.Application;
using FinCore.Api.Common;
using FinCore.Api.Contracts;
using FinCore.Domain;

namespace FinCore.Api.Endpoints;

public static class LedgerEndpoints
{
    private const string IdempotencyHeader = "Idempotency-Key";
    private const string SandboxHeader = "X-Sandbox-Secret";

    public static IEndpointRouteBuilder MapLedgerEndpoints(this IEndpointRouteBuilder app)
    {
        MapAccounts(app);
        MapTransfers(app);
        MapFunding(app);
        return app;
    }

    /// <summary>Null when the caller is authenticated; a 401 result otherwise.</summary>
    private static IResult? RequireUser(HttpContext http, out Guid userId)
    {
        var id = http.User.UserId();
        userId = id ?? Guid.Empty;

        return id is null
            ? Problems.Create(http, StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized, "A valid token is required.")
            : null;
    }

    private static void MapAccounts(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/accounts", async (
            OpenAccountRequest request,
            HttpContext http,
            AccountService accounts,
            CancellationToken ct) =>
        {
            if (Validation.Validate(request, http) is { } invalid)
            {
                return invalid;
            }

            if (RequireUser(http, out var userId) is { } unauthorized)
            {
                return unauthorized;
            }

            var (account, error) = await accounts.OpenAsync(userId, request.Currency, ct);
            return error is not null
                ? ProblemMapping.ToResult(http, error)
                : Results.Created($"/api/v1/accounts/{account!.Id}", AccountService.ToResponse(account));
        })
        .WithTags("Accounts")
        .WithName("OpenAccount")
        .WithSummary("Open a wallet in a currency (returns the existing one if it is already open)")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.WritePolicy)
        .Produces<AccountResponse>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized);

        app.MapGet("/api/v1/accounts", async (
            HttpContext http,
            AccountService accounts,
            CancellationToken ct) =>
        {
            if (RequireUser(http, out var userId) is { } unauthorized)
            {
                return unauthorized;
            }

            var list = await accounts.ListAsync(userId, ct);
            return Results.Ok(list.Select(AccountService.ToResponse).ToList());
        })
        .WithTags("Accounts")
        .WithName("ListAccounts")
        .WithSummary("List your wallets")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<List<AccountResponse>>()
        .ProducesProblem(StatusCodes.Status401Unauthorized);

        app.MapGet("/api/v1/accounts/lookup", async (
            string? code,
            string? email,
            HttpContext http,
            AccountService accounts,
            CancellationToken ct) =>
        {
            if (RequireUser(http, out var userId) is { } unauthorized)
            {
                return unauthorized;
            }

            var (rows, error) = await accounts.LookupAsync(userId, code, email, ct);
            if (error is not null)
            {
                return ProblemMapping.ToResult(http, error);
            }

            return Results.Ok(new AccountLookupListResponse(rows!
                .Select(row => new AccountLookupResponse(
                    row.AccountId, row.Code, row.Currency, row.OwnerName, row.IsSelf))
                .ToList()));
        })
        .WithTags("Accounts")
        .WithName("LookupAccount")
        .WithSummary("Find a wallet to send money to, by its code or by its owner's email")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<AccountLookupListResponse>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapGet("/api/v1/accounts/{accountId:guid}", async (
            Guid accountId,
            HttpContext http,
            AccountService accounts,
            CancellationToken ct) =>
        {
            if (RequireUser(http, out var userId) is { } unauthorized)
            {
                return unauthorized;
            }

            var account = await accounts.GetAsync(userId, accountId, ct);
            return account is null
                ? ProblemMapping.ToResult(http, ProblemCodes.NotFound)
                : Results.Ok(AccountService.ToResponse(account));
        })
        .WithTags("Accounts")
        .WithName("GetAccount")
        .WithSummary("Read one of your wallets")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<AccountResponse>()
        .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapGet("/api/v1/accounts/{accountId:guid}/statement", async (
            Guid accountId,
            int? limit,
            Guid? before,
            HttpContext http,
            AccountService accounts,
            CancellationToken ct) =>
        {
            if (RequireUser(http, out var userId) is { } unauthorized)
            {
                return unauthorized;
            }

            var page = await accounts.StatementAsync(userId, accountId, limit ?? 20, before, ct);
            if (page is null)
            {
                return ProblemMapping.ToResult(http, ProblemCodes.NotFound);
            }

            return Results.Ok(new StatementResponse(
                page.Account.Id,
                page.Account.Code,
                page.Account.Currency,
                page.Account.BalanceMinor,
                page.Items,
                page.NextCursor));
        })
        .WithTags("Accounts")
        .WithName("GetStatement")
        .WithSummary("Page through a wallet's ledger lines, newest first")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<StatementResponse>()
        .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static void MapTransfers(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/transfers/preview", async (
            TransferRequest request,
            HttpContext http,
            LedgerService ledger,
            CancellationToken ct) =>
        {
            if (Validation.Validate(request, http) is { } invalid)
            {
                return invalid;
            }

            if (RequireUser(http, out var userId) is { } unauthorized)
            {
                return unauthorized;
            }

            var (preview, error) = await ledger.PreviewAsync(
                userId,
                request.FromAccountId,
                request.ToAccountId,
                request.AmountMinor,
                request.Currency,
                ct);

            if (error is not null)
            {
                return ProblemMapping.ToResult(http, error);
            }

            return Results.Ok(new TransferPreviewResponse(
                preview!.FromAccountId,
                preview.ToAccountId,
                preview.FromCode,
                preview.ToCode,
                preview.ToOwnerName,
                preview.AmountMinor,
                preview.FeeMinor,
                preview.TotalMinor,
                preview.Currency,
                preview.FromBalanceMinor,
                preview.SufficientFunds));
        })
        .WithTags("Transfers")
        .WithName("PreviewTransfer")
        .WithSummary("What a transfer would cost, without moving anything")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<TransferPreviewResponse>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapPost("/api/v1/transfers", async (
            TransferRequest request,
            HttpContext http,
            LedgerService ledger,
            CancellationToken ct) =>
        {
            if (Validation.Validate(request, http) is { } invalid)
            {
                return invalid;
            }

            if (RequireUser(http, out var userId) is { } unauthorized)
            {
                return unauthorized;
            }

            string idempotencyKey = http.Request.Headers[IdempotencyHeader].ToString();
            if (string.IsNullOrWhiteSpace(idempotencyKey))
            {
                return ProblemMapping.ToResult(http, ProblemCodes.IdempotencyKeyRequired);
            }

            var (outcome, error) = await ledger.TransferAsync(
                userId,
                request.FromAccountId,
                request.ToAccountId,
                request.AmountMinor,
                request.Currency,
                request.Description,
                idempotencyKey,
                http.TraceIdentifier,
                ct);

            if (error is not null)
            {
                return ProblemMapping.ToResult(http, error);
            }

            var entry = outcome!.Entry;
            var response = new TransferResponse(
                entry.Reference,
                entry.Kind.ToString(),
                request.FromAccountId,
                request.ToAccountId,
                request.AmountMinor,
                outcome.FeeMinor,
                entry.Lines[0].Currency,
                entry.Description,
                entry.CreatedAt,
                outcome.Replayed,
                entry.Status.ToString());

            // 201 for a new posting, 200 for a replay: the caller can tell "moved the money" from
            // "you already asked me this" without parsing the body.
            return outcome.Replayed
                ? Results.Ok(response)
                : Results.Created($"/api/v1/transfers/{response.Reference}", response);
        })
        .WithTags("Transfers")
        .WithName("CreateTransfer")
        .WithSummary("Move money between two wallets (requires Idempotency-Key)")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.WritePolicy)
        .Produces<TransferResponse>(StatusCodes.Status201Created)
        .Produces<TransferResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapGet("/api/v1/transfers/{reference}", async (
            string reference,
            HttpContext http,
            LedgerService ledger,
            CancellationToken ct) =>
        {
            if (RequireUser(http, out var userId) is { } unauthorized)
            {
                return unauthorized;
            }

            var owner = http.User.IsAdmin() ? (Guid?)null : userId;
            var entry = await ledger.FindByReferenceAsync(reference, owner, ct);
            if (entry is null)
            {
                return ProblemMapping.ToResult(http, ProblemCodes.NotFound);
            }

            var (reversalOf, reversedBy) = await ledger.LinkedReferencesAsync(entry, ct);

            return Results.Ok(new PostingResponse(
                entry.Reference,
                entry.Kind.ToString(),
                entry.Description,
                entry.CreatedAt,
                entry.Lines
                    .Select(line => new PostingLineResponse(
                        line.AccountId,
                        line.Direction.ToString(),
                        line.AmountMinor,
                        line.BalanceAfterMinor,
                        line.Currency))
                    .ToList(),
                entry.Status.ToString(),
                reversalOf,
                reversedBy));
        })
        .WithTags("Transfers")
        .WithName("GetTransfer")
        .WithSummary("Read one posting by its reference, with every line")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<PostingResponse>()
        .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapPost("/api/v1/transfers/{reference}/reverse", async (
            string reference,
            ReversalRequest? request,
            HttpContext http,
            LedgerService ledger,
            CancellationToken ct) =>
        {
            if (request is not null && Validation.Validate(request, http) is { } invalid)
            {
                return invalid;
            }

            if (RequireUser(http, out var userId) is { } unauthorized)
            {
                return unauthorized;
            }

            string idempotencyKey = http.Request.Headers[IdempotencyHeader].ToString();
            if (string.IsNullOrWhiteSpace(idempotencyKey))
            {
                return ProblemMapping.ToResult(http, ProblemCodes.IdempotencyKeyRequired);
            }

            var (outcome, error) = await ledger.ReverseAsync(
                userId,
                reference,
                request?.Reason,
                idempotencyKey,
                http.TraceIdentifier,
                http.User.IsAdmin(),
                ct);

            if (error is not null)
            {
                return ProblemMapping.ToResult(http, error);
            }

            var reversal = outcome!.Reversal;
            var response = new ReversalResponse(
                reversal.Reference,
                outcome.Original.Reference,
                reversal.Lines
                    .Where(line => line.Direction == EntryDirection.Debit)
                    .Sum(line => line.AmountMinor),
                reversal.Lines[0].Currency,
                reversal.Status.ToString(),
                reversal.CreatedAt,
                outcome.Replayed);

            // 201 for a new reversal, 200 for a replay: the same contract the transfer endpoint
            // keeps, because a client retrying either one needs to tell the two apart.
            return outcome.Replayed
                ? Results.Ok(response)
                : Results.Created($"/api/v1/transfers/{response.Reference}", response);
        })
        .WithTags("Transfers")
        .WithName("ReverseTransfer")
        .WithSummary("Undo a posting by writing its mirror image (requires Idempotency-Key)")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.WritePolicy)
        .Produces<ReversalResponse>(StatusCodes.Status201Created)
        .Produces<ReversalResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapGet("/api/v1/transactions", async (
            Guid? accountId,
            string? kind,
            string? status,
            DateTimeOffset? from,
            DateTimeOffset? to,
            int? limit,
            Guid? before,
            HttpContext http,
            LedgerService ledger,
            CancellationToken ct) =>
        {
            if (RequireUser(http, out var userId) is { } unauthorized)
            {
                return unauthorized;
            }

            if (!TryParseFilter(kind, out JournalKind? kindFilter)
                || !TryParseFilter(status, out JournalStatus? statusFilter))
            {
                return Problems.Create(
                    http,
                    StatusCodes.Status400BadRequest,
                    ProblemCodes.ValidationFailed,
                    "kind must be Transfer, Deposit, Withdrawal, Adjustment or Reversal; status must be Posted or Reversed.");
            }

            var (items, nextCursor) = await ledger.ListTransactionsAsync(
                userId,
                accountId,
                kindFilter,
                statusFilter,
                from,
                to,
                limit ?? 20,
                before,
                ct);

            var response = new TransactionListResponse(
                items.Select(row => new TransactionSummaryResponse(
                    row.Entry.Reference,
                    row.Entry.Kind.ToString(),
                    row.Entry.Status.ToString(),
                    row.Entry.Description,
                    row.Entry.Lines.Count == 0 ? string.Empty : row.Entry.Lines[0].Currency,
                    row.Entry.Lines
                        .Where(line => line.Direction == EntryDirection.Debit)
                        .Sum(line => line.AmountMinor),
                    row.Entry.Lines.Count,
                    row.ReversalOf,
                    row.ReversedBy,
                    row.Entry.CreatedAt)).ToList(),
                nextCursor);

            return Results.Ok(response);
        })
        .WithTags("Transfers")
        .WithName("ListTransactions")
        .WithSummary("Every posting that belongs to you, newest first, with filters")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<TransactionListResponse>()
        .ProducesProblem(StatusCodes.Status400BadRequest);
    }

    /// <summary>
    /// An absent filter is not an error; an unparseable one is. Parsing numbers as enum values is
    /// refused too, so <c>?kind=3</c> cannot quietly mean <c>Withdrawal</c>.
    /// </summary>
    private static bool TryParseFilter<T>(string? value, out T? parsed)
        where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            parsed = null;
            return true;
        }

        if (Enum.TryParse<T>(value, ignoreCase: true, out var result) && Enum.IsDefined(result))
        {
            parsed = result;
            return true;
        }

        parsed = null;
        return false;
    }

    private static void MapFunding(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/accounts/{accountId:guid}/deposits", async (
            Guid accountId,
            MoneyRequest request,
            HttpContext http,
            LedgerService ledger,
            IConfiguration configuration,
            CancellationToken ct) =>
        {
            if (Validation.Validate(request, http) is { } invalid)
            {
                return invalid;
            }

            if (!SandboxSecretMatches(http, configuration))
            {
                return ProblemMapping.ToResult(http, ProblemCodes.InvalidSandboxSecret);
            }

            if (RequireUser(http, out var userId) is { } unauthorized)
            {
                return unauthorized;
            }

            var (outcome, error) = await ledger.DepositAsync(
                userId,
                accountId,
                request.AmountMinor,
                request.Description,
                http.Request.Headers[IdempotencyHeader].ToString(),
                http.TraceIdentifier,
                ct);

            return error is not null
                ? ProblemMapping.ToResult(http, error)
                : Results.Created(
                    $"/api/v1/transfers/{outcome!.Entry.Reference}",
                    new { reference = outcome.Entry.Reference, amountMinor = request.AmountMinor, replayed = outcome.Replayed });
        })
        .WithTags("Funding")
        .WithName("CreateDeposit")
        .WithSummary("Fund a wallet from the sandbox settlement account (requires X-Sandbox-Secret)")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.WritePolicy)
        .Produces(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapPost("/api/v1/accounts/{accountId:guid}/withdrawals", async (
            Guid accountId,
            MoneyRequest request,
            HttpContext http,
            LedgerService ledger,
            IConfiguration configuration,
            CancellationToken ct) =>
        {
            if (Validation.Validate(request, http) is { } invalid)
            {
                return invalid;
            }

            if (!SandboxSecretMatches(http, configuration))
            {
                return ProblemMapping.ToResult(http, ProblemCodes.InvalidSandboxSecret);
            }

            if (RequireUser(http, out var userId) is { } unauthorized)
            {
                return unauthorized;
            }

            var (outcome, error) = await ledger.WithdrawAsync(
                userId,
                accountId,
                request.AmountMinor,
                request.Description,
                http.Request.Headers[IdempotencyHeader].ToString(),
                http.TraceIdentifier,
                ct);

            return error is not null
                ? ProblemMapping.ToResult(http, error)
                : Results.Created(
                    $"/api/v1/transfers/{outcome!.Entry.Reference}",
                    new { reference = outcome.Entry.Reference, amountMinor = request.AmountMinor, replayed = outcome.Replayed });
        })
        .WithTags("Funding")
        .WithName("CreateWithdrawal")
        .WithSummary("Send money out of a wallet to the sandbox settlement account")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.WritePolicy)
        .Produces(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status409Conflict);
    }

    /// <summary>
    /// The sandbox secret is a development affordance, not a security boundary: it is compared in
    /// constant time so a wrong guess cannot be refined by timing, and when it is not configured
    /// funding is simply unavailable rather than open.
    /// </summary>
    private static bool SandboxSecretMatches(HttpContext http, IConfiguration configuration)
    {
        string? expected = configuration["Sandbox:Secret"];
        if (string.IsNullOrWhiteSpace(expected))
        {
            return false;
        }

        string provided = http.Request.Headers[SandboxHeader].ToString();
        if (provided.Length == 0)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(provided),
            Encoding.UTF8.GetBytes(expected));
    }
}
