using System.ComponentModel.DataAnnotations;

namespace FinCore.Api.Contracts;

public sealed record OpenAccountRequest(
    [property: Required, RegularExpression("^[A-Za-z]{3}$", ErrorMessage = "Use a three-letter ISO-4217 code such as EGP.")]
    string Currency);

/// <summary>
/// <c>BalanceMinor</c> is the number the client must do arithmetic with; <c>Balance</c> is the
/// same number formatted for display. Sending only a decimal string would invite a client to
/// parse money into a float.
/// </summary>
public sealed record AccountResponse(
    Guid Id,
    string Code,
    string Currency,
    long BalanceMinor,
    string Balance,
    string Status,
    DateTimeOffset CreatedAt);

public sealed record TransferRequest(
    [property: Required] Guid FromAccountId,
    [property: Required] Guid ToAccountId,
    [property: Range(1, long.MaxValue, ErrorMessage = "The amount must be at least 1 minor unit.")] long AmountMinor,
    [property: Required, RegularExpression("^[A-Za-z]{3}$")] string Currency,
    [property: MaxLength(280)] string? Description);

public sealed record TransferResponse(
    string Reference,
    string Kind,
    Guid FromAccountId,
    Guid ToAccountId,
    long AmountMinor,
    long FeeMinor,
    string Currency,
    string? Description,
    DateTimeOffset CreatedAt,
    bool Replayed);

public sealed record MoneyRequest(
    [property: Range(1, long.MaxValue, ErrorMessage = "The amount must be at least 1 minor unit.")] long AmountMinor,
    [property: MaxLength(280)] string? Description);

public sealed record StatementLineResponse(
    Guid LineId,
    string Reference,
    string Kind,
    string Direction,
    long AmountMinor,
    long BalanceAfterMinor,
    string? Description,
    DateTimeOffset CreatedAt);

public sealed record StatementResponse(
    Guid AccountId,
    string Code,
    string Currency,
    long BalanceMinor,
    IReadOnlyList<StatementLineResponse> Items,
    Guid? NextCursor);

public sealed record PageResponse<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages);

public sealed record PostingLineResponse(
    Guid AccountId,
    string Direction,
    long AmountMinor,
    long BalanceAfterMinor,
    string Currency);

/// <summary>
/// A posting read back exactly as it was written: every line, every account, every amount. The
/// transfer view above is a convenience for the client that made the request; this one is the
/// record.
/// </summary>
public sealed record PostingResponse(
    string Reference,
    string Kind,
    string? Description,
    DateTimeOffset CreatedAt,
    IReadOnlyList<PostingLineResponse> Lines);
