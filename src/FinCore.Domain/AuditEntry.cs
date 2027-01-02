namespace FinCore.Domain;

/// <summary>
/// The operator actions worth remembering. A string, not an enum, for the same reason the webhook
/// types are: these names end up in an API response and in a support query, and renaming a C#
/// member must not silently rewrite history.
/// </summary>
public static class AuditActions
{
    public const string AccountFrozen = "account.frozen";
    public const string AccountUnfrozen = "account.unfrozen";
    public const string TransferReversed = "transfer.reversed";
    public const string WebhookCreated = "webhook.created";
    public const string WebhookDeleted = "webhook.deleted";
    public const string WebhookSecretRotated = "webhook.secret-rotated";
}

/// <summary>
/// Who did what, to what, and when. Append-only: there is no update path and no delete path in
/// this API, because an audit trail that can be edited answers a different question than the one
/// it was written for.
///
/// The row is added to the same <c>SaveChanges</c> as the action it describes, so an operator
/// cannot freeze an account without the record of it, and a rolled-back action leaves no record
/// claiming it happened.
/// </summary>
public sealed class AuditEntry : AuditableEntity
{
    private AuditEntry()
    {
    }

    /// <summary>Null when the platform did it rather than a person.</summary>
    public Guid? ActorUserId { get; private set; }

    /// <summary>One of <see cref="AuditActions"/>.</summary>
    public string Action { get; private set; } = null!;

    /// <summary>What kind of thing was acted on: <c>account</c>, <c>journal-entry</c>, <c>webhook</c>.</summary>
    public string TargetType { get; private set; } = null!;

    /// <summary>The target's public identifier - an account code, a reference - not its row id.</summary>
    public string? TargetId { get; private set; }

    public string Summary { get; private set; } = null!;

    public string? CorrelationId { get; private set; }

    public static AuditEntry Record(
        Guid? actorUserId,
        string action,
        string targetType,
        string? targetId,
        string summary,
        string? correlationId = null)
    {
        if (string.IsNullOrWhiteSpace(action))
        {
            throw new DomainValidationException("An audit entry needs an action.");
        }

        if (string.IsNullOrWhiteSpace(summary))
        {
            throw new DomainValidationException("An audit entry needs a summary of what happened.");
        }

        return new AuditEntry
        {
            ActorUserId = actorUserId,
            Action = Truncate(action.Trim(), 60),
            TargetType = Truncate(targetType.Trim(), 40),
            TargetId = string.IsNullOrWhiteSpace(targetId) ? null : Truncate(targetId.Trim(), 80),
            Summary = Truncate(summary.Trim(), 500),
            CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? null : Truncate(correlationId.Trim(), 64),
        };
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
