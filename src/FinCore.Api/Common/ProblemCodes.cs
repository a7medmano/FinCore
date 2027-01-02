namespace FinCore.Api.Common;

/// <summary>
/// Stable error identifiers. A client branches on the <c>code</c> extension (or the suffix of
/// <c>type</c>), never on the English <c>detail</c> text. See docs/api-contract.md section 3.
/// </summary>
public static class ProblemCodes
{
    /// <summary>HttpContext.Items key carrying the code for the problem-details customiser.</summary>
    public const string ItemKey = "fincore.problem-code";

    public const string ValidationFailed = "validation-failed";
    public const string InvalidCredentials = "invalid-credentials";
    public const string Unauthorized = "unauthorized";
    public const string TokenExpired = "token-expired";
    public const string InvalidToken = "invalid-token";
    public const string Forbidden = "forbidden";
    public const string NotFound = "not-found";
    public const string DuplicateEmail = "duplicate-email";

    // Ledger rules
    public const string InsufficientFunds = "insufficient-funds";
    public const string CurrencyMismatch = "currency-mismatch";
    public const string AccountNotActive = "account-not-active";
    public const string InvalidAmount = "invalid-amount";
    public const string SameAccount = "same-account";
    public const string UnbalancedEntry = "unbalanced-entry";
    public const string EntryNotReversible = "entry-not-reversible";

    // Request-shape rules
    public const string IdempotencyKeyRequired = "idempotency-key-required";
    public const string IdempotencyKeyReuse = "idempotency-key-reuse";
    public const string ConcurrentUpdate = "concurrent-update";
    public const string InvalidSandboxSecret = "invalid-sandbox-secret";

    // Webhooks
    public const string TooManyWebhooks = "too-many-webhooks";

    public const string RateLimited = "rate-limited";
    public const string Internal = "internal";
    public const string ServiceUnavailable = "service-unavailable";

    /// <summary>URN form of an error code: stable, and it cannot 404 like a guessed URL.</summary>
    public static string Type(string code) => $"urn:fincore:error:{code}";
}
