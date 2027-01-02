namespace FinCore.Domain;

/// <summary>
/// One posting: the thing that happened, plus the lines that moved the money. A transfer, a
/// deposit, a withdrawal, a fee and a reversal are all journal entries, so there is exactly one
/// way money can enter, leave, move inside or come back out of the system.
///
/// The entry is the unit of atomicity. If its lines do not balance, it does not exist.
/// </summary>
public sealed class JournalEntry : AuditableEntity
{
    private readonly List<LedgerLine> _lines = [];

    private JournalEntry()
    {
    }

    /// <summary>Customer-facing identifier, e.g. <c>TRF-20261228-9C3A1B77</c>.</summary>
    public string Reference { get; private set; } = null!;

    public JournalKind Kind { get; private set; }

    /// <summary>
    /// Whether the posting still stands. A reversal does not delete or edit anything: it writes
    /// the mirror image and marks the original <see cref="JournalStatus.Reversed"/>, which is the
    /// only kind of correction that keeps the ledger an audit trail.
    /// </summary>
    public JournalStatus Status { get; private set; } = JournalStatus.Posted;

    /// <summary>Who asked for it. Null for system postings such as a fee sweep.</summary>
    public Guid? UserId { get; private set; }

    /// <summary>
    /// The caller's idempotency key, when it sent one. Unique per user, so a retried request
    /// finds the first one instead of moving the money twice.
    /// </summary>
    public string? IdempotencyKey { get; private set; }

    /// <summary>
    /// A hash of the request that produced this entry. A retry with the same key and the same
    /// body replays; the same key with a different body is a client bug and is refused.
    /// </summary>
    public string? PayloadHash { get; private set; }

    public string? Description { get; private set; }

    /// <summary>The request's correlation id, so a ledger line can be traced back to one HTTP call.</summary>
    public string? CorrelationId { get; private set; }

    /// <summary>Set on a reversal only: the entry it undoes.</summary>
    public Guid? ReversalOfEntryId { get; private set; }

    /// <summary>Set on a reversed entry only: the reversal that undid it.</summary>
    public Guid? ReversedByEntryId { get; private set; }

    public IReadOnlyList<LedgerLine> Lines => _lines;

    public static JournalEntry Create(
        JournalKind kind,
        Guid? userId,
        string? idempotencyKey,
        string? payloadHash,
        string? description,
        string? correlationId,
        DateTimeOffset now,
        Guid? reversalOfEntryId = null) => new()
        {
            Reference = NewReference(kind, now),
            Kind = kind,
            Status = JournalStatus.Posted,
            UserId = userId,
            IdempotencyKey = idempotencyKey,
            PayloadHash = payloadHash,
            Description = Trim(description),
            CorrelationId = correlationId,
            ReversalOfEntryId = reversalOfEntryId,
        };

    /// <summary>
    /// Posts one side of the entry. The account is moved here and the resulting balance is
    /// captured on the line, so a line cannot exist without the money having moved.
    /// </summary>
    public LedgerLine Post(Account account, EntryDirection direction, long amountMinor)
    {
        long balanceAfter = direction == EntryDirection.Credit
            ? account.Credit(amountMinor)
            : account.Debit(amountMinor);

        var line = LedgerLine.Create(Id, account.Id, direction, amountMinor, balanceAfter, account.Currency);
        _lines.Add(line);
        return line;
    }

    /// <summary>The invariant: for every entry, sum(debits) == sum(credits), and it has two sides.</summary>
    public void EnsureBalanced()
    {
        if (_lines.Count < 2)
        {
            throw new UnbalancedJournalEntryException(Reference, 0, 0);
        }

        long debits = _lines.Where(line => line.Direction == EntryDirection.Debit).Sum(line => line.AmountMinor);
        long credits = _lines.Where(line => line.Direction == EntryDirection.Credit).Sum(line => line.AmountMinor);

        if (debits != credits)
        {
            throw new UnbalancedJournalEntryException(Reference, debits, credits);
        }
    }

    /// <summary>
    /// Refuses to take back a posting that cannot be taken back. Reversing a reversal would move
    /// the money a second time rather than undo the first move, and reversing an already reversed
    /// entry would double the refund; both are client errors, not ledger states.
    /// </summary>
    public void EnsureReversible()
    {
        if (Kind == JournalKind.Reversal)
        {
            throw new EntryNotReversibleException(Reference, "it is itself a reversal");
        }

        if (Status == JournalStatus.Reversed)
        {
            throw new EntryNotReversibleException(Reference, "it is already reversed");
        }
    }

    /// <summary>Marks the entry as undone by the given reversal. Called once, under the row lock.</summary>
    public void MarkReversed(Guid reversalEntryId)
    {
        EnsureReversible();
        Status = JournalStatus.Reversed;
        ReversedByEntryId = reversalEntryId;
    }

    /// <summary>Sum of the credited side: the amount the entry moved, fees excluded.</summary>
    public long CreditedMinor => _lines.Where(line => line.Direction == EntryDirection.Credit).Sum(line => line.AmountMinor);

    private static string NewReference(JournalKind kind, DateTimeOffset now)
    {
        string prefix = kind switch
        {
            JournalKind.Transfer => "TRF",
            JournalKind.Deposit => "DEP",
            JournalKind.Withdrawal => "WDR",
            JournalKind.Reversal => "REV",
            _ => "ADJ",
        };

        // Eight hex characters from the random tail of a UUID v7. The *first* bytes of a v7 id
        // are its timestamp, so two entries posted in the same second would share them - the
        // random tail is what makes the reference unique rather than merely date-shaped.
        string suffix = Convert.ToHexString(Guid.CreateVersion7().ToByteArray()[^4..]);
        return $"{prefix}-{now:yyyyMMdd}-{suffix}";
    }

    private static string? Trim(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
