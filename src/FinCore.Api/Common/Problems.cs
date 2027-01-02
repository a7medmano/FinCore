using Microsoft.AspNetCore.Mvc;

namespace FinCore.Api.Common;

/// <summary>Builds the problem-details responses the contract documents, with a stable code.</summary>
public static class Problems
{
    public static IResult Create(HttpContext http, int status, string code, string detail)
    {
        http.Items[ProblemCodes.ItemKey] = code;

        return Results.Problem(
            statusCode: status,
            title: TitleFor(code),
            detail: detail,
            type: ProblemCodes.Type(code));
    }

    public static ProblemDetails Details(int status, string code, string detail) => new()
    {
        Status = status,
        Title = TitleFor(code),
        Detail = detail,
        Type = ProblemCodes.Type(code),
    };

    public static string TitleFor(string code) => code switch
    {
        ProblemCodes.DuplicateEmail => "Email already registered",
        ProblemCodes.InvalidCredentials => "Invalid credentials",
        ProblemCodes.InvalidToken => "Invalid or expired token",
        ProblemCodes.TokenExpired => "Access token expired",
        ProblemCodes.Unauthorized => "Authentication required",
        ProblemCodes.Forbidden => "Not allowed",
        ProblemCodes.NotFound => "Resource not found",
        ProblemCodes.ValidationFailed => "One or more validation errors occurred.",
        ProblemCodes.InsufficientFunds => "Insufficient funds",
        ProblemCodes.CurrencyMismatch => "Currency mismatch",
        ProblemCodes.AccountNotActive => "Account cannot move money",
        ProblemCodes.InvalidAmount => "Invalid amount",
        ProblemCodes.SameAccount => "Source and destination are the same account",
        ProblemCodes.UnbalancedEntry => "The posting does not balance",
        ProblemCodes.EntryNotReversible => "The posting cannot be reversed",
        ProblemCodes.IdempotencyKeyRequired => "Idempotency-Key header required",
        ProblemCodes.IdempotencyKeyReuse => "Idempotency key reused with a different request",
        ProblemCodes.ConcurrentUpdate => "The account changed while this request ran",
        ProblemCodes.InvalidSandboxSecret => "Invalid sandbox secret",
        ProblemCodes.TooManyWebhooks => "Too many webhook endpoints",
        ProblemCodes.RateLimited => "Too many requests",
        _ => "Request could not be completed",
    };
}
