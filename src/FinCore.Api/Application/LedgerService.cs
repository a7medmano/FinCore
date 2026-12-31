using System.Security.Cryptography;
using System.Text;
using FinCore.Api.Common;
using FinCore.Domain;
using FinCore.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FinCore.Api.Application;

public sealed record LedgerOutcome(JournalEntry Entry, bool Replayed, long FeeMinor);

/// <summary>
/// The only place money moves.
///
/// Every operation follows the same shape, and the shape is the point:
/// <list type="number">
/// <item>open a transaction;</item>
/// <item>answer a repeated idempotency key from the entry it already produced;</item>
/// <item>lock every account the posting touches with <c>SELECT ... FOR UPDATE</c>, in id order;</item>
/// <item>post a balanced journal entry - the accounts move as the lines are created;</item>
/// <item>save once and commit once.</item>
/// </list>
///
/// The lock order is deterministic, so two transfers in opposite directions queue instead of
/// deadlocking. The lock is what makes the balance check meaningful: between reading a balance
/// and writing it back, nobody else can read the same row for update, so two concurrent
/// withdrawals cannot both see enough money.
/// </summary>
public sealed class LedgerService(
    AppDbContext dbContext,
    IOptions<LedgerOptions> options,
    TimeProvider timeProvider,
    ILogger<LedgerService> logger)
{
    private readonly LedgerOptions _options = options.Value;

    public Task<(LedgerOutcome? Outcome, string? Error)> TransferAsync(
        Guid userId,
        Guid fromAccountId,
        Guid toAccountId,
        long amountMinor,
        string currency,
        string? description,
        string? idempotencyKey,
        string? correlationId,
        CancellationToken cancellationToken) =>
        ExecuteAsync(
            JournalKind.Transfer,
            userId,
            fromAccountId,
            toAccountId,
            amountMinor,
            currency,
            description,
            idempotencyKey,
            correlationId,
            chargeFee: true,
            ownedAccountId: fromAccountId,
            cancellationToken);

    public async Task<(LedgerOutcome? Outcome, string? Error)> DepositAsync(
        Guid userId,
        Guid accountId,
        long amountMinor,
        string? description,
        string? idempotencyKey,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        // The wallet decides the currency; the settlement account for that currency is the
        // counterparty. Reading it first is what stops a USD deposit being posted against the
        // EGP settlement account.
        string? currency = await CurrencyOfAsync(accountId, cancellationToken);
        if (currency is null)
        {
            return (null, ProblemCodes.NotFound);
        }

        var settlementId = await FindSystemAccountIdAsync(_options.SettlementAccountCode, currency, cancellationToken);
        if (settlementId is null)
        {
            logger.LogError("The settlement account for {Currency} is missing; deposits are unavailable.", currency);
            return (null, ProblemCodes.ServiceUnavailable);
        }

        return await ExecuteAsync(
            JournalKind.Deposit,
            userId,
            settlementId.Value,
            accountId,
            amountMinor,
            currency,
            description,
            idempotencyKey,
            correlationId,
            chargeFee: false,
            ownedAccountId: accountId,
            cancellationToken);
    }

    public async Task<(LedgerOutcome? Outcome, string? Error)> WithdrawAsync(
        Guid userId,
        Guid accountId,
        long amountMinor,
        string? description,
        string? idempotencyKey,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        string? currency = await CurrencyOfAsync(accountId, cancellationToken);
        if (currency is null)
        {
            return (null, ProblemCodes.NotFound);
        }

        var settlementId = await FindSystemAccountIdAsync(_options.SettlementAccountCode, currency, cancellationToken);
        if (settlementId is null)
        {
            logger.LogError("The settlement account for {Currency} is missing; withdrawals are unavailable.", currency);
            return (null, ProblemCodes.ServiceUnavailable);
        }

        return await ExecuteAsync(
            JournalKind.Withdrawal,
            userId,
            accountId,
            settlementId.Value,
            amountMinor,
            currency,
            description,
            idempotencyKey,
            correlationId,
            chargeFee: false,
            ownedAccountId: accountId,
            cancellationToken);
    }

    /// <summary>Reads an entry back by reference, scoped to its owner unless the caller is an admin.</summary>
    public async Task<JournalEntry?> FindByReferenceAsync(
        string reference,
        Guid? ownerUserId,
        CancellationToken cancellationToken)
    {
        var query = dbContext.JournalEntries
            .AsNoTracking()
            .Include(entry => entry.Lines)
            .Where(entry => entry.Reference == reference);

        if (ownerUserId is not null)
        {
            query = query.Where(entry => entry.UserId == ownerUserId);
        }

        return await query.SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<JournalEntry?> FindByIdempotencyKeyAsync(
        Guid userId,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        await dbContext.JournalEntries
            .AsNoTracking()
            .Include(entry => entry.Lines)
            .SingleOrDefaultAsync(
                entry => entry.UserId == userId && entry.IdempotencyKey == idempotencyKey,
                cancellationToken);

    private async Task<(LedgerOutcome? Outcome, string? Error)> ExecuteAsync(
        JournalKind kind,
        Guid userId,
        Guid debitAccountId,
        Guid creditAccountId,
        long amountMinor,
        string currency,
        string? description,
        string? idempotencyKey,
        string? correlationId,
        bool chargeFee,
        Guid ownedAccountId,
        CancellationToken cancellationToken)
    {
        if (amountMinor <= 0)
        {
            return (null, ProblemCodes.InvalidAmount);
        }

        if (debitAccountId == creditAccountId)
        {
            return (null, ProblemCodes.SameAccount);
        }

        string normalisedCurrency;
        try
        {
            normalisedCurrency = Money.Normalise(currency);
        }
        catch (DomainException)
        {
            return (null, ProblemCodes.ValidationFailed);
        }

        string payloadHash = Hash(kind, debitAccountId, creditAccountId, amountMinor, normalisedCurrency, description);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // A key that has already produced an entry replays it. The same key with a different body
        // is a client bug: replaying would answer for money that was never moved.
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var existing = await FindTrackedByIdempotencyKeyAsync(userId, idempotencyKey, cancellationToken);
            if (existing is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return string.Equals(existing.PayloadHash, payloadHash, StringComparison.Ordinal)
                    ? (new LedgerOutcome(existing, Replayed: true, FeeOf(existing, creditAccountId)), null)
                    : (null, ProblemCodes.IdempotencyKeyReuse);
            }
        }

        long feeMinor = chargeFee ? _options.TransferFeeMinor : 0;
        Guid? feeAccountId = null;
        if (feeMinor > 0)
        {
            feeAccountId = await FindSystemAccountIdAsync(_options.FeeAccountCode, normalisedCurrency, cancellationToken);
            if (feeAccountId is null)
            {
                logger.LogWarning(
                    "Fee account {Code}-{Currency} is missing; posting without a fee.",
                    _options.FeeAccountCode,
                    normalisedCurrency);
                feeMinor = 0;
            }
        }

        var ids = new List<Guid> { debitAccountId, creditAccountId };
        if (feeAccountId is not null)
        {
            ids.Add(feeAccountId.Value);
        }

        var accounts = await LockAccountsAsync(ids, cancellationToken);
        var debit = accounts.FirstOrDefault(account => account.Id == debitAccountId);
        var credit = accounts.FirstOrDefault(account => account.Id == creditAccountId);
        var feeAccount = feeAccountId is null ? null : accounts.FirstOrDefault(account => account.Id == feeAccountId);

        if (debit is null || credit is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return (null, ProblemCodes.NotFound);
        }

        if (feeAccount is null)
        {
            feeMinor = 0;
        }

        // Ownership is checked after the lock, so the answer cannot be produced from a row that
        // changed between the check and the write. A missing account and someone else's account
        // answer the same way: no oracle for which ids exist.
        if (ownedAccountId == debitAccountId ? debit.UserId != userId : credit.UserId != userId)
        {
            await transaction.RollbackAsync(cancellationToken);
            return (null, ProblemCodes.NotFound);
        }

        if (!string.Equals(debit.Currency, normalisedCurrency, StringComparison.Ordinal)
            || !string.Equals(credit.Currency, normalisedCurrency, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(cancellationToken);
            return (null, ProblemCodes.CurrencyMismatch);
        }

        var entry = JournalEntry.Create(
            kind,
            userId,
            string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim(),
            payloadHash,
            description,
            correlationId,
            timeProvider.GetUtcNow());

        try
        {
            // The sender pays the amount plus the fee; the receiver gets the amount; the fee
            // account keeps the difference. One entry, three lines, still balanced.
            entry.Post(debit, EntryDirection.Debit, checked(amountMinor + feeMinor));
            entry.Post(credit, EntryDirection.Credit, amountMinor);
            if (feeMinor > 0 && feeAccount is not null)
            {
                entry.Post(feeAccount, EntryDirection.Credit, feeMinor);
            }

            entry.EnsureBalanced();
        }
        catch (DomainException exception)
        {
            await transaction.RollbackAsync(cancellationToken);
            return (null, MapDomainError(exception));
        }

        dbContext.JournalEntries.Add(entry);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            logger.LogWarning("Concurrent update on {Reference}; the caller should retry.", entry.Reference);
            return (null, ProblemCodes.ConcurrentUpdate);
        }
        catch (DbUpdateException)
        {
            // Two identical requests can pass the pre-check together; the unique index on
            // (UserId, IdempotencyKey) picks one winner. The loser rolls back and answers with
            // the winner's entry, which is exactly what an idempotent retry should return.
            await transaction.RollbackAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();

            var winner = string.IsNullOrWhiteSpace(idempotencyKey)
                ? null
                : await FindByIdempotencyKeyAsync(userId, idempotencyKey.Trim(), cancellationToken);

            if (winner is not null)
            {
                return (new LedgerOutcome(winner, Replayed: true, FeeOf(winner, creditAccountId)), null);
            }

            throw;
        }

        return (new LedgerOutcome(entry, Replayed: false, feeMinor), null);
    }

    /// <summary>
    /// Locks the given accounts for the rest of the transaction. The ORDER BY is not decoration:
    /// it is what turns a potential deadlock between two opposite transfers into a queue.
    /// </summary>
    private async Task<List<Account>> LockAccountsAsync(
        IReadOnlyCollection<Guid> accountIds,
        CancellationToken cancellationToken)
    {
        var ids = accountIds.Distinct().OrderBy(id => id).ToArray();

        await dbContext.Database.ExecuteSqlRawAsync(
            "SELECT 1 FROM \"Accounts\" WHERE \"Id\" = ANY({0}) ORDER BY \"Id\" FOR UPDATE",
            [ids],
            cancellationToken);

        return await dbContext.Accounts.Where(account => ids.Contains(account.Id)).ToListAsync(cancellationToken);
    }

    private async Task<JournalEntry?> FindTrackedByIdempotencyKeyAsync(
        Guid userId,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        await dbContext.JournalEntries
            .Include(entry => entry.Lines)
            .SingleOrDefaultAsync(
                entry => entry.UserId == userId && entry.IdempotencyKey == idempotencyKey,
                cancellationToken);

    private async Task<Guid?> FindSystemAccountIdAsync(
        string code,
        string currency,
        CancellationToken cancellationToken) =>
        await dbContext.Accounts
            .AsNoTracking()
            .Where(account => account.IsSystem && account.Code == code + "-" + currency)
            .Select(account => (Guid?)account.Id)
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<string?> CurrencyOfAsync(Guid accountId, CancellationToken cancellationToken) =>
        await dbContext.Accounts.AsNoTracking()
            .Where(account => account.Id == accountId)
            .Select(account => account.Currency)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>The fee an existing entry charged: everything debited minus what reached the destination.</summary>
    private static long FeeOf(JournalEntry entry, Guid creditAccountId)
    {
        long debits = entry.Lines.Where(line => line.Direction == EntryDirection.Debit).Sum(line => line.AmountMinor);
        long credited = entry.Lines
            .Where(line => line.Direction == EntryDirection.Credit && line.AccountId == creditAccountId)
            .Sum(line => line.AmountMinor);

        return debits - credited;
    }

    /// <summary>A stable fingerprint of the request, so a replayed key can be told from a reused one.</summary>
    private static string Hash(
        JournalKind kind,
        Guid debitAccountId,
        Guid creditAccountId,
        long amountMinor,
        string currency,
        string? description)
    {
        string canonical = string.Join(
            '|',
            kind,
            debitAccountId.ToString("N"),
            creditAccountId.ToString("N"),
            amountMinor.ToString(System.Globalization.CultureInfo.InvariantCulture),
            currency,
            description?.Trim() ?? string.Empty);

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static string MapDomainError(DomainException exception) => exception switch
    {
        InsufficientFundsException => ProblemCodes.InsufficientFunds,
        CurrencyMismatchException => ProblemCodes.CurrencyMismatch,
        AccountNotActiveException => ProblemCodes.AccountNotActive,
        InvalidAmountException => ProblemCodes.InvalidAmount,
        UnbalancedJournalEntryException => ProblemCodes.UnbalancedEntry,
        _ => ProblemCodes.ValidationFailed,
    };
}
