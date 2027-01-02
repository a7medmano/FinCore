namespace FinCore.Domain;

public enum WebhookEventStatus
{
    /// <summary>Written, not yet delivered to every subscriber. <c>NextAttemptAt</c> says when.</summary>
    Pending,

    Delivered,

    /// <summary>The retry budget is spent. The payload and the last error stay for an operator.</summary>
    Failed,
}

/// <summary>
/// Something the platform did, recorded as a row in the same transaction that did it.
///
/// This is the outbox: the event is written by the same <c>SaveChanges</c> as the money, so there
/// is no window in which a transfer committed and its event did not exist, and no window in which
/// an event exists for a transfer that rolled back. The dispatcher only ever reads rows, which is
/// why a crash mid-delivery costs an attempt, not an event.
/// </summary>
public sealed class WebhookEvent : AuditableEntity
{
    private WebhookEvent()
    {
    }

    public Guid UserId { get; private set; }

    public string Type { get; private set; } = null!;

    /// <summary>The exact JSON body a receiver gets, signed as-is.</summary>
    public string Payload { get; private set; } = null!;

    public WebhookEventStatus Status { get; private set; }

    /// <summary>Delivery rounds attempted. One round covers every subscribed endpoint.</summary>
    public int Attempts { get; private set; }

    public DateTimeOffset NextAttemptAt { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    public string? LastError { get; private set; }

    public static WebhookEvent Enqueue(Guid id, Guid userId, string type, string payload, DateTimeOffset now) => new()
    {
        Id = id,
        UserId = userId,
        Type = type,
        Payload = payload,
        Status = WebhookEventStatus.Pending,
        Attempts = 0,
        NextAttemptAt = now,
    };

    public void RecordSuccess(DateTimeOffset now)
    {
        Attempts++;
        Status = WebhookEventStatus.Delivered;
        DeliveredAt = now;
        LastError = null;
        NextAttemptAt = now;
    }

    /// <summary>
    /// Records a failed round. When the budget is spent the event becomes Failed and keeps the
    /// error, because "the receiver was down" is the first thing support needs to know.
    /// </summary>
    public void RecordFailure(string error, DateTimeOffset now)
    {
        Attempts++;
        LastError = error;

        var next = WebhookRetryPolicy.NextAttemptAfter(Attempts, now);
        if (next is null)
        {
            Status = WebhookEventStatus.Failed;
            NextAttemptAt = DateTimeOffset.MaxValue;
            return;
        }

        Status = WebhookEventStatus.Pending;
        NextAttemptAt = next.Value;
    }

    /// <summary>A manual replay: back to the front of the queue, with the reason kept in the log.</summary>
    public void Requeue(DateTimeOffset now)
    {
        Attempts = 0;
        Status = WebhookEventStatus.Pending;
        NextAttemptAt = now;
        DeliveredAt = null;
    }
}
