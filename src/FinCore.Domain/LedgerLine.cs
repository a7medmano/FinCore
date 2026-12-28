namespace FinCore.Domain;

/// <summary>
/// One side of one posting: an account, a direction and an amount. Lines are immutable once
/// written - a correction is a new journal entry, never an edit to an old one. That is what makes
/// the ledger an audit trail rather than a mutable table.
/// </summary>
public sealed class LedgerLine : AuditableEntity
{
    private LedgerLine()
    {
    }

    public Guid JournalEntryId { get; private set; }

    public Guid AccountId { get; private set; }

    public EntryDirection Direction { get; private set; }

    public long AmountMinor { get; private set; }

    /// <summary>
    /// The account's balance immediately after this line was applied. Storing it makes a
    /// statement a single indexed read instead of a running sum over every earlier line, and it
    /// pins the history: if the balance is ever recomputed differently, the two disagree loudly.
    /// </summary>
    public long BalanceAfterMinor { get; private set; }

    public string Currency { get; private set; } = null!;

    internal static LedgerLine Create(
        Guid journalEntryId,
        Guid accountId,
        EntryDirection direction,
        long amountMinor,
        long balanceAfterMinor,
        string currency) => new()
        {
            JournalEntryId = journalEntryId,
            AccountId = accountId,
            Direction = direction,
            AmountMinor = amountMinor,
            BalanceAfterMinor = balanceAfterMinor,
            Currency = currency,
        };
}
