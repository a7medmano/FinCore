namespace FinCore.Api.Contracts;

public sealed record AdminAccountResponse(
    Guid Id,
    string Code,
    string? OwnerEmail,
    string Currency,
    long BalanceMinor,
    string Status,
    bool IsSystem,
    DateTimeOffset CreatedAt);

/// <summary>
/// One account as two independent numbers: the balance the API reads and the balance the ledger
/// lines add up to. They must agree; a drift is the one bug this system refuses to hide.
/// </summary>
public sealed record IntegrityAccountRow(
    Guid AccountId,
    string Code,
    string Currency,
    long StoredBalanceMinor,
    long LedgerBalanceMinor,
    int LineCount);

/// <summary>One recorded operator action. The actor's email is resolved at read time.</summary>
public sealed record AuditEntryResponse(
    Guid Id,
    Guid? ActorUserId,
    string? ActorEmail,
    string Action,
    string TargetType,
    string? TargetId,
    string Summary,
    string? CorrelationId,
    DateTimeOffset CreatedAt);

public sealed record IntegrityResponse(
    bool IsConsistent,
    int AccountsChecked,
    int JournalEntriesChecked,
    long SumOfAllBalancesMinor,
    IReadOnlyList<IntegrityAccountRow> DriftedAccounts,
    IReadOnlyList<string> UnbalancedEntries,
    DateTimeOffset CheckedAt);
