using FinCore.Api.Common;
using FinCore.Api.Contracts;
using FinCore.Domain;
using FinCore.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinCore.Api.Application;

/// <summary>
/// Operator tools: look at every account, stop an account from moving money, and prove the
/// ledger still adds up.
/// </summary>
public sealed class AdminService(AppDbContext dbContext, TimeProvider timeProvider)
{
    public async Task<PageResponse<AdminAccountResponse>> ListAccountsAsync(
        string? email,
        string? currency,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var (normalisedPage, normalisedSize) = Paging.Normalise(page, pageSize);

        var query =
            from account in dbContext.Accounts.AsNoTracking()
            join user in dbContext.Users.AsNoTracking() on account.UserId equals user.Id into owners
            from owner in owners.DefaultIfEmpty()
            select new { account, OwnerEmail = owner == null ? null : owner.Email };

        if (!string.IsNullOrWhiteSpace(email))
        {
            string needle = email.Trim().ToLowerInvariant();
            query = query.Where(row => row.OwnerEmail != null && row.OwnerEmail.Contains(needle));
        }

        if (!string.IsNullOrWhiteSpace(currency))
        {
            string code = currency.Trim().ToUpperInvariant();
            query = query.Where(row => row.account.Currency == code);
        }

        int total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(row => row.account.Code)
            .Skip((normalisedPage - 1) * normalisedSize)
            .Take(normalisedSize)
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(row => new AdminAccountResponse(
                row.account.Id,
                row.account.Code,
                row.OwnerEmail,
                row.account.Currency,
                row.account.BalanceMinor,
                row.account.Status.ToString(),
                row.account.IsSystem,
                row.account.CreatedAt))
            .ToList();

        return Paging.ToResponse(items, normalisedPage, normalisedSize, total);
    }

    public Task<(AdminAccountResponse? Account, string? Error)> FreezeAsync(
        Guid accountId,
        Guid? actorUserId,
        CancellationToken cancellationToken) =>
        SetStatusAsync(accountId, freeze: true, actorUserId, cancellationToken);

    public Task<(AdminAccountResponse? Account, string? Error)> UnfreezeAsync(
        Guid accountId,
        Guid? actorUserId,
        CancellationToken cancellationToken) =>
        SetStatusAsync(accountId, freeze: false, actorUserId, cancellationToken);

    private async Task<(AdminAccountResponse? Account, string? Error)> SetStatusAsync(
        Guid accountId,
        bool freeze,
        Guid? actorUserId,
        CancellationToken cancellationToken)
    {
        var account = await dbContext.Accounts.SingleOrDefaultAsync(candidate => candidate.Id == accountId, cancellationToken);
        if (account is null)
        {
            return (null, ProblemCodes.NotFound);
        }

        // A frozen settlement or fee account would stop deposits, withdrawals or fees for every
        // customer at once. That is not an operator action, it is an outage.
        if (account.IsSystem)
        {
            return (null, ProblemCodes.Forbidden);
        }

        try
        {
            if (freeze)
            {
                account.Freeze();
            }
            else
            {
                account.Unfreeze();
            }
        }
        catch (DomainException exception)
        {
            return (null, exception is AccountNotActiveException ? ProblemCodes.AccountNotActive : ProblemCodes.ValidationFailed);
        }

        AuditLog.Record(
            dbContext,
            actorUserId,
            freeze ? AuditActions.AccountFrozen : AuditActions.AccountUnfrozen,
            "account",
            account.Code,
            $"Wallet {account.Code} ({account.Currency}) was {(freeze ? "frozen" : "unfrozen")} by an operator.");

        WebhookPublisher.PublishAccountStatus(
            dbContext,
            timeProvider,
            account,
            freeze ? WebhookEventTypes.AccountFrozen : WebhookEventTypes.AccountUnfrozen);

        string? ownerEmail = account.UserId is null
            ? null
            : await dbContext.Users.AsNoTracking()
                .Where(user => user.Id == account.UserId)
                .Select(user => user.Email)
                .FirstOrDefaultAsync(cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        return (new AdminAccountResponse(
            account.Id,
            account.Code,
            ownerEmail,
            account.Currency,
            account.BalanceMinor,
            account.Status.ToString(),
            account.IsSystem,
            account.CreatedAt), null);
    }

    /// <summary>
    /// Recomputes every balance from the ledger lines and compares it with the stored value.
    /// This is the endpoint that answers "how do you know?" without asking anyone to trust the
    /// service layer: it reads the rows, not the code that wrote them.
    /// </summary>
    public async Task<IntegrityResponse> CheckIntegrityAsync(CancellationToken cancellationToken)
    {
        var drifted = new List<IntegrityAccountRow>();
        var unbalanced = new List<string>();
        int accountsChecked = 0;
        int entriesChecked = 0;
        long sumOfBalances = 0;

        await dbContext.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            var connection = dbContext.Database.GetDbConnection();

            const string accountsSql = """
                SELECT a."Id",
                       a."Code",
                       a."Currency",
                       a."BalanceMinor",
                       COALESCE(SUM(CASE WHEN l."Direction" = 'Credit' THEN l."AmountMinor" ELSE -l."AmountMinor" END), 0)::bigint AS "LedgerBalance",
                       COUNT(l."Id")::int AS "LineCount"
                FROM "Accounts" a
                LEFT JOIN "LedgerLines" l ON l."AccountId" = a."Id"
                GROUP BY a."Id", a."Code", a."Currency", a."BalanceMinor"
                ORDER BY a."Code"
                """;

            await using (var command = connection.CreateCommand())
            {
                command.CommandText = accountsSql;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    accountsChecked++;
                    var accountId = reader.GetGuid(0);
                    string code = reader.GetString(1);
                    string currency = reader.GetString(2);
                    long stored = reader.GetInt64(3);
                    long ledger = reader.GetInt64(4);
                    int lineCount = reader.GetInt32(5);

                    sumOfBalances += stored;

                    if (stored != ledger)
                    {
                        drifted.Add(new IntegrityAccountRow(accountId, code, currency, stored, ledger, lineCount));
                    }
                }
            }

            const string entriesSql = """
                SELECT j."Reference",
                       SUM(CASE WHEN l."Direction" = 'Debit' THEN l."AmountMinor" ELSE 0 END)::bigint AS "Debits",
                       SUM(CASE WHEN l."Direction" = 'Credit' THEN l."AmountMinor" ELSE 0 END)::bigint AS "Credits",
                       COUNT(l."Id")::int AS "LineCount"
                FROM "JournalEntries" j
                JOIN "LedgerLines" l ON l."JournalEntryId" = j."Id"
                GROUP BY j."Id", j."Reference"
                ORDER BY j."Reference"
                """;

            await using (var command = connection.CreateCommand())
            {
                command.CommandText = entriesSql;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    entriesChecked++;
                    string reference = reader.GetString(0);
                    long debits = reader.GetInt64(1);
                    long credits = reader.GetInt64(2);
                    int lineCount = reader.GetInt32(3);

                    if (debits != credits || lineCount < 2)
                    {
                        unbalanced.Add(reference);
                    }
                }
            }
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync();
        }

        return new IntegrityResponse(
            IsConsistent: drifted.Count == 0 && unbalanced.Count == 0 && sumOfBalances == 0,
            AccountsChecked: accountsChecked,
            JournalEntriesChecked: entriesChecked,
            SumOfAllBalancesMinor: sumOfBalances,
            DriftedAccounts: drifted,
            UnbalancedEntries: unbalanced,
            CheckedAt: timeProvider.GetUtcNow());
    }
}
