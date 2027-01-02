using FinCore.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FinCore.Infrastructure.Persistence.Configurations;

public sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("AuditEntries");
        builder.HasKey(entry => entry.Id);

        builder.Property(entry => entry.Action).HasMaxLength(60).IsRequired();
        builder.Property(entry => entry.TargetType).HasMaxLength(40).IsRequired();
        builder.Property(entry => entry.TargetId).HasMaxLength(80);
        builder.Property(entry => entry.Summary).HasMaxLength(500).IsRequired();
        builder.Property(entry => entry.CorrelationId).HasMaxLength(64);

        // The two ways this table is read: "what happened, newest first" and "what happened to
        // this account".
        builder.HasIndex(entry => entry.CreatedAt).HasDatabaseName("ix_audit_entries_created_at");
        builder.HasIndex(entry => new { entry.TargetType, entry.TargetId })
            .HasDatabaseName("ix_audit_entries_target");
        builder.HasIndex(entry => entry.Action).HasDatabaseName("ix_audit_entries_action");

        // The actor is deliberately not a foreign key with a cascade: deleting a user must not
        // delete the record of what they did.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(entry => entry.ActorUserId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
