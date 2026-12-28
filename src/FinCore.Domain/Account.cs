namespace FinCore.Domain;

/// <summary>
/// A balance that money can move in and out of. One row per (owner, currency).
///
/// The balance is denormalised on purpose: recomputing it from every ledger line on each read
/// would turn the busiest query in the system into a table scan. It is therefore a cache of the
/// ledger, and two things keep it honest: every change goes through <see cref="Credit"/> or
/// <see cref="Debit"/> in the same transaction as the ledger lines that explain it, and
/// <see cref="Version"/> is an optimistic concurrency token so two writers can never silently
/// overwrite each other (docs/architecture.md D4, D5).
/// </summary>
public sealed class Account : AuditableEntity
{
    private Account()
    {
    }

    /// <summary>Null on a system account: the settlement and fee accounts belong to the ledger, not a person.</summary>
    public Guid? UserId { get; private set; }

    /// <summary>Human-readable identifier, unique. Shown to the customer, referenced in support.</summary>
    public string Code { get; private set; } = null!;

    public string Currency { get; private set; } = null!;

    /// <summary>Balance in minor units. Never negative: <see cref="Debit"/> refuses to cross zero.</summary>
    public long BalanceMinor { get; private set; }

    public AccountStatus Status { get; private set; }

    public bool IsSystem { get; private set; }

    /// <summary>Bumped by every mutation and mapped as a concurrency token.</summary>
    public long Version { get; private set; }

    public static Account Open(Guid userId, string code, string currency) => new()
    {
        UserId = userId,
        Code = RequireCode(code),
        Currency = Money.Normalise(currency),
        Status = AccountStatus.Active,
        BalanceMinor = 0,
        IsSystem = false,
    };

    /// <summary>
    /// A ledger-owned account. The settlement account is the outside world: money entering the
    /// system debits it, money leaving credits it, so its balance is the negative of everything
    /// the customers hold. The fee account collects what the bank keeps.
    /// </summary>
    public static Account OpenSystem(string code, string currency) => new()
    {
        UserId = null,
        Code = RequireCode(code),
        Currency = Money.Normalise(currency),
        Status = AccountStatus.Active,
        BalanceMinor = 0,
        IsSystem = true,
    };

    public long Credit(long amountMinor)
    {
        RequirePositive(amountMinor);
        RequireActive();
        BalanceMinor = checked(BalanceMinor + amountMinor);
        Version++;
        return BalanceMinor;
    }

    public long Debit(long amountMinor)
    {
        RequirePositive(amountMinor);
        RequireActive();

        // A system account is the mirror of the outside world: the settlement account goes
        // negative by exactly the money the customers hold, which is why the sum of every balance
        // in the system is zero. A customer account is never allowed below zero.
        if (!IsSystem && BalanceMinor < amountMinor)
        {
            throw new InsufficientFundsException(Id, BalanceMinor, amountMinor);
        }

        BalanceMinor -= amountMinor;
        Version++;
        return BalanceMinor;
    }

    public void Freeze()
    {
        if (Status == AccountStatus.Closed)
        {
            throw new AccountNotActiveException(Id, Status);
        }

        Status = AccountStatus.Frozen;
        Version++;
    }

    public void Unfreeze()
    {
        if (Status == AccountStatus.Closed)
        {
            throw new AccountNotActiveException(Id, Status);
        }

        Status = AccountStatus.Active;
        Version++;
    }

    /// <summary>
    /// Used by the integrity check when the cached balance and the ledger disagree, and by the
    /// seeding path. It is deliberately explicit: nothing in the request pipeline calls it.
    /// </summary>
    public void Reconcile(long expectedBalanceMinor)
    {
        BalanceMinor = expectedBalanceMinor;
        Version++;
    }

    private void RequireActive()
    {
        if (Status != AccountStatus.Active)
        {
            throw new AccountNotActiveException(Id, Status);
        }
    }

    private static void RequirePositive(long amountMinor)
    {
        if (amountMinor <= 0)
        {
            throw new InvalidAmountException(amountMinor);
        }
    }

    private static string RequireCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 40)
        {
            throw new DomainValidationException("An account code is required and must be 40 characters or fewer.");
        }

        return code.Trim().ToUpperInvariant();
    }
}
