using FinCore.Domain;
using FinCore.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FinCore.Infrastructure.Persistence;

/// <summary>
/// Creates the rows the ledger cannot work without: one settlement and one fee account per
/// supported currency, an administrator, and - only when asked for - a small demo population.
///
/// Everything it posts goes through the same domain objects the API uses, so the seed data
/// satisfies the same invariants as production data. A seeder that writes balances directly is
/// a seeder that hides bugs.
/// </summary>
public sealed class DatabaseSeeder(
    AppDbContext dbContext,
    IConfiguration configuration,
    IPasswordHasher passwordHasher,
    TimeProvider timeProvider,
    ILogger<DatabaseSeeder> logger)
{
    /// <summary>The outside world: money entering the system debits it, money leaving credits it.</summary>
    public const string SettlementCode = "SYS-SETTLEMENT";

    /// <summary>Where the bank's cut lands.</summary>
    public const string FeeCode = "SYS-FEES";

    public static readonly string[] Currencies = ["EGP", "USD"];

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("Default")))
        {
            logger.LogInformation("No connection string configured; skipping migrations and seeding.");
            return;
        }

        if (configuration.GetValue("Database:MigrateOnStartup", false))
        {
            logger.LogInformation("Applying migrations.");
            await dbContext.Database.MigrateAsync(cancellationToken);
        }

        if (!configuration.GetValue("Seed:Enabled", false))
        {
            return;
        }

        await SeedAsync(cancellationToken);
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        foreach (string currency in Currencies)
        {
            await EnsureSystemAccountAsync(SettlementCode, currency, cancellationToken);
            await EnsureSystemAccountAsync(FeeCode, currency, cancellationToken);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        string? adminEmail = configuration["Seed:AdminEmail"];
        string? adminPassword = configuration["Seed:AdminPassword"];
        if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(adminPassword))
        {
            await EnsureUserAsync(adminEmail, adminPassword, "FinCore Admin", UserRole.Admin, cancellationToken);
        }

        string? demoPassword = configuration["Seed:DemoPassword"];
        if (!string.IsNullOrWhiteSpace(demoPassword))
        {
            await SeedDemoAsync(demoPassword, cancellationToken);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task EnsureSystemAccountAsync(string code, string currency, CancellationToken cancellationToken)
    {
        if (await dbContext.Accounts.AnyAsync(account => account.Code == code + "-" + currency, cancellationToken))
        {
            return;
        }

        dbContext.Accounts.Add(Account.OpenSystem(code + "-" + currency, currency));
        logger.LogInformation("Seeded system account {Code}-{Currency}.", code, currency);
    }

    private async Task<User> EnsureUserAsync(
        string email,
        string password,
        string fullName,
        UserRole role,
        CancellationToken cancellationToken)
    {
        string normalised = email.Trim().ToLowerInvariant();
        var existing = await dbContext.Users.SingleOrDefaultAsync(user => user.Email == normalised, cancellationToken);
        if (existing is not null)
        {
            return existing;
        }

        var user = User.Create(normalised, passwordHasher.Hash(password), fullName, role);
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Seeded {Role} user {Email}.", role, normalised);
        return user;
    }

    /// <summary>
    /// Two customers, two funded wallets and one transfer, so the deployed demo has a statement
    /// worth looking at. Every balance here is the result of a journal entry, never a direct write.
    /// </summary>
    private async Task SeedDemoAsync(string demoPassword, CancellationToken cancellationToken)
    {
        var demo = await EnsureUserAsync("demo@fincore.dev", demoPassword, "Demo Customer", UserRole.Customer, cancellationToken);
        var sara = await EnsureUserAsync("sara@fincore.dev", demoPassword, "Sara Hassan", UserRole.Customer, cancellationToken);

        var demoAccount = await EnsureWalletAsync(demo, "EGP", cancellationToken);
        var saraAccount = await EnsureWalletAsync(sara, "EGP", cancellationToken);

        if (await dbContext.JournalEntries.AnyAsync(entry => entry.Kind == JournalKind.Deposit, cancellationToken))
        {
            return;
        }

        await PostAsync(JournalKind.Deposit, demo.Id, 2_500_000, demoAccount, "Opening balance", cancellationToken);
        await PostAsync(JournalKind.Deposit, sara.Id, 1_000_000, saraAccount, "Opening balance", cancellationToken);
        await PostAsync(JournalKind.Transfer, demo.Id, 125_000, saraAccount, "Rent share", cancellationToken, from: demoAccount);

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Seeded demo customers and their ledger history.");
    }

    private async Task<Account> EnsureWalletAsync(User user, string currency, CancellationToken cancellationToken)
    {
        var existing = await dbContext.Accounts
            .FirstOrDefaultAsync(account => account.UserId == user.Id && account.Currency == currency, cancellationToken);

        if (existing is not null)
        {
            return existing;
        }

        var account = Account.Open(user.Id, $"ACC-{currency}-{Guid.CreateVersion7().ToString("N")[^6..].ToUpperInvariant()}", currency);
        dbContext.Accounts.Add(account);
        await dbContext.SaveChangesAsync(cancellationToken);
        return account;
    }

    /// <summary>
    /// Posts a journal entry through the domain: the settlement account is the counterparty for
    /// money entering the system, the fee account for the bank's cut.
    /// </summary>
    private async Task PostAsync(
        JournalKind kind,
        Guid userId,
        long amountMinor,
        Account counterparty,
        string description,
        CancellationToken cancellationToken,
        Account? from = null)
    {
        var settlement = await dbContext.Accounts
            .SingleAsync(account => account.Code == SettlementCode + "-" + counterparty.Currency, cancellationToken);

        var entry = JournalEntry.Create(
            kind,
            userId,
            idempotencyKey: null,
            payloadHash: null,
            description,
            correlationId: "seed",
            timeProvider.GetUtcNow());

        if (from is null)
        {
            entry.Post(settlement, EntryDirection.Debit, amountMinor);
            entry.Post(counterparty, EntryDirection.Credit, amountMinor);
        }
        else
        {
            entry.Post(from, EntryDirection.Debit, amountMinor);
            entry.Post(counterparty, EntryDirection.Credit, amountMinor);
        }

        entry.EnsureBalanced();
        dbContext.JournalEntries.Add(entry);
    }
}
