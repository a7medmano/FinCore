using FinCore.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FinCore.Infrastructure.Persistence.Configurations;

public sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("Accounts");
        builder.HasKey(account => account.Id);

        builder.Property(account => account.Code).HasMaxLength(40).IsRequired();
        builder.Property(account => account.Currency).HasMaxLength(3).IsRequired();
        builder.Property(account => account.BalanceMinor).IsRequired();
        builder.Property(account => account.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(account => account.IsSystem).IsRequired();

        // The optimistic concurrency token. EF adds `WHERE "Version" = @original` to every
        // UPDATE and raises DbUpdateConcurrencyException when a second writer won the race.
        builder.Property(account => account.Version).IsConcurrencyToken().IsRequired();

        builder.HasIndex(account => account.Code).IsUnique().HasDatabaseName("ux_accounts_code");
        builder.HasIndex(account => account.UserId).HasDatabaseName("ix_accounts_user_id");

        // One open wallet per currency per customer, enforced by the database rather than by a
        // check-then-insert the service layer hopes nobody races. System accounts have a NULL
        // owner and PostgreSQL treats NULLs as distinct, so they are unaffected.
        builder.HasIndex(account => new { account.UserId, account.Currency })
            .IsUnique()
            .HasDatabaseName("ux_accounts_user_currency")
            .HasFilter("\"Status\" <> 'Closed'");

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(account => account.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        // A customer balance below zero is not a state this system has. Refusing it in the
        // database too means a bug in the service layer cannot quietly mint money. System
        // accounts are exempt: the settlement account carries the negative of everything the
        // customers hold, which is what keeps the sum of all balances at zero.
        builder.ToTable(table => table.HasCheckConstraint(
            "ck_accounts_balance_non_negative", "\"IsSystem\" OR \"BalanceMinor\" >= 0"));
    }
}

public sealed class JournalEntryConfiguration : IEntityTypeConfiguration<JournalEntry>
{
    public void Configure(EntityTypeBuilder<JournalEntry> builder)
    {
        builder.ToTable("JournalEntries");
        builder.HasKey(entry => entry.Id);

        builder.Property(entry => entry.Reference).HasMaxLength(40).IsRequired();
        builder.Property(entry => entry.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(entry => entry.IdempotencyKey).HasMaxLength(100);
        builder.Property(entry => entry.PayloadHash).HasMaxLength(64);
        builder.Property(entry => entry.Description).HasMaxLength(280);
        builder.Property(entry => entry.CorrelationId).HasMaxLength(64);
        builder.Property(entry => entry.Status).HasConversion<string>().HasMaxLength(20).IsRequired();

        builder.HasIndex(entry => entry.Reference).IsUnique().HasDatabaseName("ux_journal_entries_reference");

        // One key per user, and NULL keys are allowed many times over: the filter is what makes
        // that possible in PostgreSQL.
        builder.HasIndex(entry => new { entry.UserId, entry.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("ux_journal_entries_user_idempotency")
            .HasFilter("\"IdempotencyKey\" IS NOT NULL");

        builder.HasIndex(entry => entry.CreatedAt).HasDatabaseName("ix_journal_entries_created_at");

        // A reversal points at what it undoes, and the original points at the entry that undid it.
        // Both are nullable: most entries are never reversed.
        builder.HasIndex(entry => entry.ReversalOfEntryId).HasDatabaseName("ix_journal_entries_reversal_of");
        builder.HasIndex(entry => entry.UserId).HasDatabaseName("ix_journal_entries_user_id");

        builder.HasMany(entry => entry.Lines)
            .WithOne()
            .HasForeignKey(line => line.JournalEntryId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Metadata.FindNavigation(nameof(JournalEntry.Lines))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class LedgerLineConfiguration : IEntityTypeConfiguration<LedgerLine>
{
    public void Configure(EntityTypeBuilder<LedgerLine> builder)
    {
        builder.ToTable("LedgerLines");
        builder.HasKey(line => line.Id);

        builder.Property(line => line.Direction).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(line => line.AmountMinor).IsRequired();
        builder.Property(line => line.BalanceAfterMinor).IsRequired();
        builder.Property(line => line.Currency).HasMaxLength(3).IsRequired();

        // The statement query: one account, newest first, cursor on (CreatedAt, Id).
        builder.HasIndex(line => new { line.AccountId, line.CreatedAt })
            .HasDatabaseName("ix_ledger_lines_account_created_at");

        builder.HasOne<Account>()
            .WithMany()
            .HasForeignKey(line => line.AccountId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.ToTable(table => table.HasCheckConstraint(
            "ck_ledger_lines_amount_positive", "\"AmountMinor\" > 0"));
    }
}
