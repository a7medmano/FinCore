using System.Security.Cryptography;
using System.Text;
using FinCore.Api.Common;
using FinCore.Domain;
using FinCore.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FinCore.Api.Application;

public sealed record LedgerOutcome(JournalEntry Entry, bool Replayed, long FeeMinor);

/// <summary>What a reversal did: the entry it wrote and the entry it undid.</summary>
public sealed record ReversalOutcome(JournalEntry Reversal, JournalEntry Original, bool Replayed);

/// <summary>
/// What a transfer would cost. <c>SufficientFunds</c> is a comparison against the balance at the
/// moment of the call, not a reservation: nothing is held, so the transfer itself can still fail.
/// </summary>
public sealed record TransferPreview(
    Guid FromAccountId,
    Guid ToAccountId,
    string FromCode,
    string ToCode,
    string? ToOwnerName,
    long AmountMinor,
    long FeeMinor,
    long TotalMinor,
    string Currency,
    long FromBalanceMinor,
    bool SufficientFunds);

/// <summary>One row of the customer's feed, with the references a client can actually use.</summary>
public sealed record TransactionRow(JournalEntry Entry, string? ReversalOf, string? ReversedBy);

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

        var (feeMinor, feeAccountId) = chargeFee
            ? await ResolveTransferFeeAsync(normalisedCurrency, cancellationToken)
            : (0L, (Guid?)null);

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

        // The event joins the same SaveChanges as the posting, so there is no window where the
        // money moved and the notification does not exist, or the reverse.
        WebhookPublisher.PublishJournal(dbContext, timeProvider, entry, userId, feeMinor);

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
    /// The fee a transfer in this currency will charge, and the account that keeps it. Zero when
    /// the fee account for the currency is missing, because a transfer that cannot pay its fee
    /// still has to move the money. Shared with the preview so the number a client shows and the
    /// number the ledger charges are the same number.
    /// </summary>
    private async Task<(long FeeMinor, Guid? FeeAccountId)> ResolveTransferFeeAsync(
        string currency,
        CancellationToken cancellationToken)
    {
        long feeMinor = _options.TransferFeeMinor;
        if (feeMinor <= 0)
        {
            return (0L, null);
        }

        var feeAccountId = await FindSystemAccountIdAsync(_options.FeeAccountCode, currency, cancellationToken);
        if (feeAccountId is null)
        {
            logger.LogWarning(
                "Fee account {Code}-{Currency} is missing; posting without a fee.",
                _options.FeeAccountCode,
                currency);

            return (0L, null);
        }

        return (feeMinor, feeAccountId);
    }

    /// <summary>
    /// What a transfer would cost, without moving anything. It reads and never writes: no row is
    /// locked, no balance changes, and the answer is only true at the instant it was asked - which
    /// is why the response carries the balance it compared against rather than a promise.
    /// </summary>
    public async Task<(TransferPreview? Preview, string? Error)> PreviewAsync(
        Guid userId,
        Guid fromAccountId,
        Guid toAccountId,
        long amountMinor,
        string currency,
        CancellationToken cancellationToken)
    {
        if (amountMinor <= 0)
        {
            return (null, ProblemCodes.InvalidAmount);
        }

        if (fromAccountId == toAccountId)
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

        var from = await dbContext.Accounts.AsNoTracking()
            .SingleOrDefaultAsync(account => account.Id == fromAccountId && account.UserId == userId, cancellationToken);

        if (from is null)
        {
            return (null, ProblemCodes.NotFound);
        }

        var to = await dbContext.Accounts.AsNoTracking()
            .SingleOrDefaultAsync(account => account.Id == toAccountId && account.UserId != null, cancellationToken);

        if (to is null)
        {
            return (null, ProblemCodes.NotFound);
        }

        if (!string.Equals(from.Currency, normalisedCurrency, StringComparison.Ordinal)
            || !string.Equals(to.Currency, normalisedCurrency, StringComparison.Ordinal))
        {
            return (null, ProblemCodes.CurrencyMismatch);
        }

        if (from.Status != AccountStatus.Active || to.Status != AccountStatus.Active)
        {
            return (null, ProblemCodes.AccountNotActive);
        }

        var (feeMinor, _) = await ResolveTransferFeeAsync(normalisedCurrency, cancellationToken);
        long totalMinor = checked(amountMinor + feeMinor);

        string? toOwnerName = await dbContext.Users.AsNoTracking()
            .Where(user => user.Id == to.UserId)
            .Select(user => user.FullName)
            .FirstOrDefaultAsync(cancellationToken);

        return (new TransferPreview(
            from.Id,
            to.Id,
            from.Code,
            to.Code,
            toOwnerName,
            amountMinor,
            feeMinor,
            totalMinor,
            normalisedCurrency,
            from.BalanceMinor,
            from.BalanceMinor >= totalMinor), null);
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
        return HashCanonical(
            kind.ToString(),
            debitAccountId.ToString("N"),
            creditAccountId.ToString("N"),
            amountMinor.ToString(System.Globalization.CultureInfo.InvariantCulture),
            currency,
            description?.Trim() ?? string.Empty);
    }

    /// <summary>A stable fingerprint of an ordered list of request fields.</summary>
    private static string HashCanonical(params string[] parts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', parts)))).ToLowerInvariant();

    /// <summary>
    /// Undoes a posting by writing its mirror image. Nothing is deleted and nothing is edited: the
    /// original keeps its lines and gains a status, and a second balanced entry explains the money
    /// coming back - which is the only kind of correction that survives an audit.
    ///
    /// The reversal is exact, fees included: reversing a transfer that charged 2.50 returns the
    /// 2.50 as well. It can still fail with <c>insufficient-funds</c>, and that is correct: a
    /// receiver who already spent the money cannot be debited for it.
    /// </summary>
    public async Task<(ReversalOutcome? Outcome, string? Error)> ReverseAsync(
        Guid userId,
        string reference,
        string? reason,
        string? idempotencyKey,
        string? correlationId,
        bool isAdmin,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return (null, ProblemCodes.NotFound);
        }

        string trimmedKey = idempotencyKey?.Trim() ?? string.Empty;
        string payloadHash = HashCanonical(
            JournalKind.Reversal.ToString(),
            reference.Trim(),
            reason?.Trim() ?? string.Empty);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        if (trimmedKey.Length > 0)
        {
            var existing = await FindTrackedByIdempotencyKeyAsync(userId, trimmedKey, cancellationToken);
            if (existing is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
                if (!string.Equals(existing.PayloadHash, payloadHash, StringComparison.Ordinal))
                {
                    return (null, ProblemCodes.IdempotencyKeyReuse);
                }

                var originalOfReplay = existing.ReversalOfEntryId is null
                    ? null
                    : await dbContext.JournalEntries.AsNoTracking()
                        .Include(entry => entry.Lines)
                        .SingleOrDefaultAsync(entry => entry.Id == existing.ReversalOfEntryId, cancellationToken);

                return originalOfReplay is null
                    ? (null, ProblemCodes.NotFound)
                    : (new ReversalOutcome(existing, originalOfReplay, Replayed: true), null);
            }
        }

        // The row is locked before its status is read, so two reversals of the same posting queue
        // instead of both deciding it is still Posted and both refunding it.
        var originalId = await dbContext.JournalEntries.AsNoTracking()
            .Where(entry => entry.Reference == reference.Trim() && (isAdmin || entry.UserId == userId))
            .Select(entry => (Guid?)entry.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (originalId is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return (null, ProblemCodes.NotFound);
        }

        await dbContext.Database.ExecuteSqlRawAsync(
            "SELECT 1 FROM \"JournalEntries\" WHERE \"Id\" = {0} FOR UPDATE",
            [originalId.Value],
            cancellationToken);

        var original = await dbContext.JournalEntries
            .Include(entry => entry.Lines)
            .SingleAsync(entry => entry.Id == originalId.Value, cancellationToken);

        try
        {
            original.EnsureReversible();
        }
        catch (DomainException exception)
        {
            await transaction.RollbackAsync(cancellationToken);
            return (null, MapDomainError(exception));
        }

        var accounts = await LockAccountsAsync(
            original.Lines.Select(line => line.AccountId).ToArray(),
            cancellationToken);
        var accountsById = accounts.ToDictionary(account => account.Id);

        if (original.Lines.Any(line => !accountsById.ContainsKey(line.AccountId)))
        {
            await transaction.RollbackAsync(cancellationToken);
            return (null, ProblemCodes.NotFound);
        }

        var reversal = JournalEntry.Create(
            JournalKind.Reversal,
            original.UserId,
            trimmedKey.Length == 0 ? null : trimmedKey,
            payloadHash,
            string.IsNullOrWhiteSpace(reason) ? $"Reversal of {original.Reference}" : reason,
            correlationId,
            timeProvider.GetUtcNow(),
            original.Id);

        try
        {
            // The mirror of the original, line for line: every debit becomes a credit, in the same
            // account order, so a reversal of a reversal would be the original again.
            foreach (var line in original.Lines.OrderBy(line => line.Id))
            {
                var account = accountsById[line.AccountId];
                var direction = line.Direction == EntryDirection.Debit
                    ? EntryDirection.Credit
                    : EntryDirection.Debit;

                reversal.Post(account, direction, line.AmountMinor);
            }

            reversal.EnsureBalanced();
        }
        catch (DomainException exception)
        {
            await transaction.RollbackAsync(cancellationToken);
            return (null, MapDomainError(exception));
        }

        original.MarkReversed(reversal.Id);
        dbContext.JournalEntries.Add(reversal);

        AuditLog.Record(
            dbContext,
            userId,
            AuditActions.TransferReversed,
            "journal-entry",
            original.Reference,
            $"Reversed {original.Reference} with {reversal.Reference}: {reversal.Description}");
        WebhookPublisher.PublishJournal(
            dbContext,
            timeProvider,
            reversal,
            original.UserId ?? userId,
            feeMinor: 0,
            reversalOf: original.Reference);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            logger.LogWarning("Concurrent reversal of {Reference}; the caller should retry.", original.Reference);
            return (null, ProblemCodes.ConcurrentUpdate);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();

            var winner = trimmedKey.Length == 0
                ? null
                : await FindByIdempotencyKeyAsync(userId, trimmedKey, cancellationToken);

            return winner is not null
                ? (new ReversalOutcome(winner, original, Replayed: true), null)
                : throw new InvalidOperationException("A reversal failed for a reason other than a duplicate key.");
        }

        return (new ReversalOutcome(reversal, original, Replayed: false), null);
    }

    /// <summary>
    /// The customer's own transaction feed: every posting that belongs to them, newest first,
    /// filterable by wallet, kind, status and period. A statement answers "what happened to this
    /// wallet"; this answers "what have I done", which is the question a support ticket asks.
    /// </summary>
    public async Task<(IReadOnlyList<TransactionRow> Items, Guid? NextCursor)> ListTransactionsAsync(
        Guid userId,
        Guid? accountId,
        JournalKind? kind,
        JournalStatus? status,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int limit,
        Guid? before,
        CancellationToken cancellationToken)
    {
        int size = Math.Clamp(limit, 1, 100);

        var query = dbContext.JournalEntries
            .AsNoTracking()
            .Include(entry => entry.Lines)
            .Where(entry => entry.UserId == userId);

        if (accountId is not null)
        {
            query = query.Where(entry => entry.Lines.Any(line => line.AccountId == accountId.Value));
        }

        if (kind is not null)
        {
            query = query.Where(entry => entry.Kind == kind.Value);
        }

        if (status is not null)
        {
            query = query.Where(entry => entry.Status == status.Value);
        }

        if (from is not null)
        {
            query = query.Where(entry => entry.CreatedAt >= from.Value);
        }

        if (to is not null)
        {
            query = query.Where(entry => entry.CreatedAt <= to.Value);
        }

        if (before is not null)
        {
            query = query.Where(entry => entry.Id < before.Value);
        }

        var rows = await query
            .OrderByDescending(entry => entry.Id)
            .Take(size + 1)
            .ToListAsync(cancellationToken);

        bool hasMore = rows.Count > size;
        var page = hasMore ? rows.Take(size).ToList() : rows;

        var linkedIds = page
            .SelectMany(entry => new[] { entry.ReversalOfEntryId, entry.ReversedByEntryId })
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();

        // One query for every linked reference on the page, rather than one per row.
        var references = linkedIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await dbContext.JournalEntries
                .AsNoTracking()
                .Where(entry => linkedIds.Contains(entry.Id))
                .Select(entry => new { entry.Id, entry.Reference })
                .ToDictionaryAsync(row => row.Id, row => row.Reference, cancellationToken);

        var items = page
            .Select(entry => new TransactionRow(
                entry,
                entry.ReversalOfEntryId is { } reversalOf && references.TryGetValue(reversalOf, out string? ofReference)
                    ? ofReference
                    : null,
                entry.ReversedByEntryId is { } reversedBy && references.TryGetValue(reversedBy, out string? byReference)
                    ? byReference
                    : null))
            .ToList();

        return (items, hasMore ? page[^1].Id : null);
    }

    /// <summary>Resolves the postings this one points at, so a response can speak in references.</summary>
    public async Task<(string? ReversalOf, string? ReversedBy)> LinkedReferencesAsync(
        JournalEntry entry,
        CancellationToken cancellationToken)
    {
        var ids = new[] { entry.ReversalOfEntryId, entry.ReversedByEntryId }
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();

        if (ids.Length == 0)
        {
            return (null, null);
        }

        var references = await dbContext.JournalEntries
            .AsNoTracking()
            .Where(candidate => ids.Contains(candidate.Id))
            .Select(candidate => new { candidate.Id, candidate.Reference })
            .ToDictionaryAsync(row => row.Id, row => row.Reference, cancellationToken);

        return (
            entry.ReversalOfEntryId is { } reversalOf && references.TryGetValue(reversalOf, out string? ofReference)
                ? ofReference
                : null,
            entry.ReversedByEntryId is { } reversedBy && references.TryGetValue(reversedBy, out string? byReference)
                ? byReference
                : null);
    }

    private static string MapDomainError(DomainException exception) => exception switch
    {
        InsufficientFundsException => ProblemCodes.InsufficientFunds,
        CurrencyMismatchException => ProblemCodes.CurrencyMismatch,
        AccountNotActiveException => ProblemCodes.AccountNotActive,
        InvalidAmountException => ProblemCodes.InvalidAmount,
        UnbalancedJournalEntryException => ProblemCodes.UnbalancedEntry,
        EntryNotReversibleException => ProblemCodes.EntryNotReversible,
        _ => ProblemCodes.ValidationFailed,
    };
}
