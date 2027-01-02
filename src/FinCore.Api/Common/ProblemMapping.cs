namespace FinCore.Api.Common;

/// <summary>
/// One place that turns a service's error code into an HTTP status and a sentence a client can
/// read. Keeping it here means an endpoint never invents its own status for the same code.
/// </summary>
public static class ProblemMapping
{
    public static IResult ToResult(HttpContext http, string code) => code switch
    {
        ProblemCodes.NotFound => Problems.Create(http, StatusCodes.Status404NotFound, code,
            "No such account, or it does not belong to you."),
        ProblemCodes.Forbidden => Problems.Create(http, StatusCodes.Status403Forbidden, code,
            "This account cannot be changed by hand."),
        ProblemCodes.InsufficientFunds => Problems.Create(http, StatusCodes.Status409Conflict, code,
            "The source account does not hold enough for this amount and the fee."),
        ProblemCodes.CurrencyMismatch => Problems.Create(http, StatusCodes.Status409Conflict, code,
            "Both accounts and the amount must be in the same currency."),
        ProblemCodes.AccountNotActive => Problems.Create(http, StatusCodes.Status409Conflict, code,
            "A frozen or closed account cannot send or receive money."),
        ProblemCodes.SameAccount => Problems.Create(http, StatusCodes.Status400BadRequest, code,
            "The source and destination accounts are the same."),
        ProblemCodes.InvalidAmount => Problems.Create(http, StatusCodes.Status400BadRequest, code,
            "The amount must be a positive number of minor units."),
        ProblemCodes.IdempotencyKeyRequired => Problems.Create(http, StatusCodes.Status400BadRequest, code,
            "Send an Idempotency-Key header so a retry cannot move the money twice."),
        ProblemCodes.IdempotencyKeyReuse => Problems.Create(http, StatusCodes.Status409Conflict, code,
            "This Idempotency-Key was already used for a different request."),
        ProblemCodes.ConcurrentUpdate => Problems.Create(http, StatusCodes.Status409Conflict, code,
            "The account changed while this request ran. Retry with the same Idempotency-Key."),
        ProblemCodes.InvalidSandboxSecret => Problems.Create(http, StatusCodes.Status401Unauthorized, code,
            "The X-Sandbox-Secret header is missing or wrong."),
        ProblemCodes.UnbalancedEntry => Problems.Create(http, StatusCodes.Status409Conflict, code,
            "The posting was refused because its two sides did not match."),
        ProblemCodes.EntryNotReversible => Problems.Create(http, StatusCodes.Status409Conflict, code,
            "This posting is already reversed, or it is a reversal itself."),
        ProblemCodes.TooManyWebhooks => Problems.Create(http, StatusCodes.Status409Conflict, code,
            "This account has reached the number of webhook endpoints it may register. Delete one first."),
        ProblemCodes.ServiceUnavailable => Problems.Create(http, StatusCodes.Status503ServiceUnavailable, code,
            "A system account is missing, so this operation is unavailable."),
        ProblemCodes.ValidationFailed => Problems.Create(http, StatusCodes.Status400BadRequest, code,
            "One or more values are not valid."),
        _ => Problems.Create(http, StatusCodes.Status400BadRequest, code, "The request could not be completed."),
    };
}
