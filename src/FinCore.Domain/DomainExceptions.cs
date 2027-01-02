namespace FinCore.Domain;

/// <summary>
/// A rule was broken. The API maps these to 409 problem-details with a stable code
/// (see docs/api-contract.md section 3); they are never a 500.
/// </summary>
public abstract class DomainException(string message) : Exception(message);

public sealed class InvalidAmountException(long amountMinor)
    : DomainException($"An amount must be a positive number of minor units; got {amountMinor}.")
{
    public long AmountMinor { get; } = amountMinor;
}

public sealed class InsufficientFundsException(Guid accountId, long availableMinor, long requestedMinor)
    : DomainException(
        $"Account {accountId} holds {availableMinor} minor units and cannot debit {requestedMinor}.")
{
    public Guid AccountId { get; } = accountId;
    public long AvailableMinor { get; } = availableMinor;
    public long RequestedMinor { get; } = requestedMinor;
}

public sealed class CurrencyMismatchException(string expected, string actual)
    : DomainException($"The account is in {expected}; the request is in {actual}.")
{
    public string Expected { get; } = expected;
    public string Actual { get; } = actual;
}

public sealed class AccountNotActiveException(Guid accountId, AccountStatus status)
    : DomainException($"Account {accountId} is {status}; only an Active account can move money.")
{
    public Guid AccountId { get; } = accountId;
    public AccountStatus Status { get; } = status;
}

/// <summary>
/// The invariant the whole design rests on: in every journal entry the debits equal the credits.
/// If this ever throws, a code path created value out of nothing.
/// </summary>
public sealed class UnbalancedJournalEntryException(string reference, long debits, long credits)
    : DomainException($"Journal entry {reference} does not balance: {debits} debited, {credits} credited.")
{
    public string Reference { get; } = reference;
    public long Debits { get; } = debits;
    public long Credits { get; } = credits;
}

public sealed class DomainValidationException(string message) : DomainException(message);

/// <summary>
/// A posting that cannot be taken back: it is already reversed, or it is itself a reversal.
/// Reversing a reversal would be a second movement of the same money rather than an undo, so the
/// API refuses it and asks for a new transfer instead.
/// </summary>
public sealed class EntryNotReversibleException(string reference, string reason)
    : DomainException($"Journal entry {reference} cannot be reversed: {reason}.")
{
    public string Reference { get; } = reference;

    public string Reason { get; } = reason;
}
