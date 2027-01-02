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
    bool Replayed,
    string Status);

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
    DateTimeOffset CreatedAt,
    string Status);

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
    IReadOnlyList<PostingLineResponse> Lines,
    string Status,
    string? ReversalOf,
    string? ReversedBy);

/// <summary>
/// A request to undo a posting. The reason is free text and ends up on the reversal entry, which
/// is the only place a reader will later find out why the money came back.
/// </summary>
public sealed record ReversalRequest([property: MaxLength(280)] string? Reason);

public sealed record ReversalResponse(
    string Reference,
    string Reverses,
    long AmountMinor,
    string Currency,
    string Status,
    DateTimeOffset CreatedAt,
    bool Replayed);

/// <summary>
/// One row of the customer's own transaction feed: the posting, not the line. <c>AmountMinor</c>
/// is the size of the posting - the total it debited - so a transfer of 100.00 with a 2.50 fee
/// reads as 102.50 moved, with the fee broken out on the transfer itself.
/// </summary>
public sealed record TransactionSummaryResponse(
    string Reference,
    string Kind,
    string Status,
    string? Description,
    string Currency,
    long AmountMinor,
    int LineCount,
    string? ReversalOf,
    string? ReversedBy,
    DateTimeOffset CreatedAt);

public sealed record TransactionListResponse(
    IReadOnlyList<TransactionSummaryResponse> Items,
    Guid? NextCursor);
