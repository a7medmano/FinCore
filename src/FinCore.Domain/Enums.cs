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
}
