using FinCore.Domain;
using Xunit;

namespace FinCore.Tests.Unit;

/// <summary>
/// An audit row is only worth having if it cannot be empty or unbounded: an action, a target and
/// a sentence that says what happened, and nothing longer than the column.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AuditEntryTests
{
    [Fact]
    public void A_recorded_action_keeps_the_actor_the_target_and_the_summary()
    {
        var actor = Guid.CreateVersion7();

        var entry = AuditEntry.Record(actor, AuditActions.AccountFrozen, "account", "ACC-EGP-123456", "frozen by an operator", "corr-1");

        Assert.Equal(actor, entry.ActorUserId);
        Assert.Equal("account.frozen", entry.Action);
        Assert.Equal("account", entry.TargetType);
        Assert.Equal("ACC-EGP-123456", entry.TargetId);
        Assert.Equal("frozen by an operator", entry.Summary);
        Assert.Equal("corr-1", entry.CorrelationId);
    }

    [Fact]
    public void An_entry_without_an_action_is_refused()
    {
        Assert.Throws<DomainValidationException>(() =>
            AuditEntry.Record(null, "  ", "account", "ACC-1", "something happened"));
    }

    [Fact]
    public void An_entry_without_a_summary_is_refused()
    {
        Assert.Throws<DomainValidationException>(() =>
            AuditEntry.Record(null, AuditActions.AccountFrozen, "account", "ACC-1", " "));
    }

    [Fact]
    public void A_long_summary_is_truncated_rather_than_rejected()
    {
        var entry = AuditEntry.Record(null, AuditActions.AccountFrozen, "account", "ACC-1", new string('x', 900));

        Assert.Equal(500, entry.Summary.Length);
    }

    [Fact]
    public void A_blank_target_is_stored_as_null()
    {
        var entry = AuditEntry.Record(null, AuditActions.WebhookCreated, "webhook", "   ", "registered");

        Assert.Null(entry.TargetId);
    }
}
