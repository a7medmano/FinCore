namespace FinCore.Domain;

public enum UserRole
{
    Customer,
    Admin,
}

public enum AccountStatus
{
    Active,
    Frozen,
    Closed,
}

/// <summary>
/// The two sides of every posting. Debit takes value out of an account, credit puts value in;
/// a journal entry is only valid when the two sides are equal.
/// </summary>
public enum EntryDirection
{
    Debit,
    Credit,
}

public enum JournalKind
{
    Transfer,
    Deposit,
    Withdrawal,
    Adjustment,

    /// <summary>
    /// The mirror of an earlier posting. A reversal is a journal entry like any other, which is
    /// what makes "undo" auditable: the original stays exactly as it was written, and a second
    /// balanced entry explains why the money came back.
    /// </summary>
    Reversal,
}

/// <summary>
/// The life of a posting. Money moves once, when the entry is written; the status records whether
/// something later took it back. There is no "pending" state because nothing here is
/// asynchronous: an entry that exists has already moved the money.
/// </summary>
public enum JournalStatus
{
    Posted,
    Reversed,
}
