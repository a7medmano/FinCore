using FinCore.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FinCore.Infrastructure.Persistence.Configurations;

public sealed class WebhookEndpointConfiguration : IEntityTypeConfiguration<WebhookEndpoint>
{
    public void Configure(EntityTypeBuilder<WebhookEndpoint> builder)
    {
        builder.ToTable("WebhookEndpoints");
        builder.HasKey(endpoint => endpoint.Id);

        builder.Property(endpoint => endpoint.Url).HasMaxLength(WebhookUrl.MaxLength).IsRequired();
        builder.Property(endpoint => endpoint.Description).HasMaxLength(200);
        builder.Property(endpoint => endpoint.Secret).HasMaxLength(128).IsRequired();
        builder.Property(endpoint => endpoint.Status).HasConversion<string>().HasMaxLength(20).IsRequired();

        // A Postgres text[] rather than a JSON column: the dispatcher asks "who subscribes to this
        // type" on every event, and an array containment check can use an index.
        builder.Property(endpoint => endpoint.EventTypes)
            .HasColumnType("text[]")
            .IsRequired();

        builder.HasIndex(endpoint => endpoint.UserId).HasDatabaseName("ix_webhook_endpoints_user_id");

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(endpoint => endpoint.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class WebhookEventConfiguration : IEntityTypeConfiguration<WebhookEvent>
{
    public void Configure(EntityTypeBuilder<WebhookEvent> builder)
    {
        builder.ToTable("WebhookEvents");
        builder.HasKey(webhookEvent => webhookEvent.Id);

        builder.Property(webhookEvent => webhookEvent.Type).HasMaxLength(60).IsRequired();
        builder.Property(webhookEvent => webhookEvent.Payload).IsRequired();
        builder.Property(webhookEvent => webhookEvent.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(webhookEvent => webhookEvent.LastError).HasMaxLength(500);

        // The dispatcher's query: due events, oldest first. Partial-looking composite index; the
        // planner uses it for both the status filter and the ordering.
        builder.HasIndex(webhookEvent => new { webhookEvent.Status, webhookEvent.NextAttemptAt })
            .HasDatabaseName("ix_webhook_events_status_next_attempt");

        builder.HasIndex(webhookEvent => new { webhookEvent.UserId, webhookEvent.CreatedAt })
            .HasDatabaseName("ix_webhook_events_user_created");

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(webhookEvent => webhookEvent.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    public void Configure(EntityTypeBuilder<WebhookDelivery> builder)
    {
        builder.ToTable("WebhookDeliveries");
        builder.HasKey(delivery => delivery.Id);

        builder.Property(delivery => delivery.Error).HasMaxLength(500);

        builder.HasIndex(delivery => new { delivery.WebhookEventId, delivery.Attempt })
            .HasDatabaseName("ix_webhook_deliveries_event_attempt");

        builder.HasOne<WebhookEvent>()
            .WithMany()
            .HasForeignKey(delivery => delivery.WebhookEventId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<WebhookEndpoint>()
            .WithMany()
            .HasForeignKey(delivery => delivery.WebhookEndpointId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
