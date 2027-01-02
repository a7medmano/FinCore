using FinCore.Api.Common;
using FinCore.Api.Contracts;
using FinCore.Domain;
using FinCore.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinCore.Api.Application;

public sealed record StatementPage(Account Account, IReadOnlyList<StatementLineResponse> Items, Guid? NextCursor);

/// <summary>Wallets and their statements. No money moves here: that is <see cref="LedgerService"/>.</summary>
public sealed class AccountService(AppDbContext dbContext, ILogger<AccountService> logger)
{
    public const int MaxStatementPageSize = 100;

    /// <summary>
    /// One wallet per currency per customer. Opening a currency twice returns the wallet that
    /// already exists rather than a second one, and the partial unique index makes that true even
    /// when two requests arrive together.
    /// </summary>
    public async Task<(Account? Account, string? Error)> OpenAsync(
        Guid userId,
        string currency,
        CancellationToken cancellationToken)
    {
        string normalised;
        try
        {
            normalised = Money.Normalise(currency);
        }
        catch (DomainException)
        {
            return (null, ProblemCodes.ValidationFailed);
        }

        var existing = await FindWalletAsync(userId, normalised, cancellationToken);
        if (existing is not null)
        {
            return (existing, null);
        }

        var account = Account.Open(userId, $"ACC-{normalised}-{Guid.CreateVersion7().ToString("N")[^6..].ToUpperInvariant()}", normalised);
        dbContext.Accounts.Add(account);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return (account, null);
        }
        catch (DbUpdateException exception)
        {
            // Two opens can pass the read together; the unique index picks one. The loser answers
            // with the winner's wallet - unless the failure was something else, which is logged
            // rather than hidden behind a 409.
            logger.LogError(exception, "Opening a {Currency} wallet failed for user {UserId}.", normalised, userId);
            dbContext.ChangeTracker.Clear();
            var winner = await FindWalletAsync(userId, normalised, cancellationToken);
            return winner is not null ? (winner, null) : (null, ProblemCodes.ConcurrentUpdate);
        }
    }

    public async Task<IReadOnlyList<Account>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
        await dbContext.Accounts
            .AsNoTracking()
            .Where(account => account.UserId == userId)
            .OrderBy(account => account.Currency)
            .ToListAsync(cancellationToken);

    public async Task<Account?> GetAsync(Guid userId, Guid accountId, CancellationToken cancellationToken) =>
        await dbContext.Accounts
            .AsNoTracking()
            .SingleOrDefaultAsync(account => account.Id == accountId && account.UserId == userId, cancellationToken);

    /// <summary>
    /// Newest first, keyset-paginated on the line id. UUID v7 ids sort by creation time, so the
    /// cursor is a single value instead of a (timestamp, id) pair a client has to carry.
    /// </summary>
    public async Task<StatementPage?> StatementAsync(
        Guid userId,
        Guid accountId,
        int limit,
        Guid? before,
        CancellationToken cancellationToken)
    {
        var account = await GetAsync(userId, accountId, cancellationToken);
        if (account is null)
        {
            return null;
        }

        int size = Math.Clamp(limit, 1, MaxStatementPageSize);

        var query =
            from line in dbContext.LedgerLines.AsNoTracking()
            join entry in dbContext.JournalEntries.AsNoTracking() on line.JournalEntryId equals entry.Id
            where line.AccountId == accountId
            select new
            {
                line.Id,
                entry.Reference,
                entry.Kind,
                line.Direction,
                line.AmountMinor,
                line.BalanceAfterMinor,
                entry.Description,
                line.CreatedAt,
                entry.Status,
            };

        if (before is not null)
        {
            query = query.Where(row => row.Id < before.Value);
        }

        var rows = await query
            .OrderByDescending(row => row.Id)
            .Take(size + 1)
            .ToListAsync(cancellationToken);

        bool hasMore = rows.Count > size;
        var page = hasMore ? rows.Take(size).ToList() : rows;

        var items = page
            .Select(row => new StatementLineResponse(
                row.Id,
                row.Reference,
                row.Kind.ToString(),
                row.Direction.ToString(),
                row.AmountMinor,
                row.BalanceAfterMinor,
                row.Description,
                row.CreatedAt,
                row.Status.ToString()))
            .ToList();

        return new StatementPage(account, items, hasMore ? page[^1].Id : null);
    }

    public static AccountResponse ToResponse(Account account) => new(
        account.Id,
        account.Code,
        account.Currency,
        account.BalanceMinor,
        FormatMinor(account.BalanceMinor),
        account.Status.ToString(),
        account.CreatedAt);

    /// <summary>Minor units as a decimal string with two places. Display only.</summary>
    public static string FormatMinor(long minor) =>
        (minor / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    private Task<Account?> FindWalletAsync(Guid userId, string currency, CancellationToken cancellationToken) =>
        dbContext.Accounts.SingleOrDefaultAsync(
            account => account.UserId == userId && account.Currency == currency && account.Status != AccountStatus.Closed,
            cancellationToken);
}
