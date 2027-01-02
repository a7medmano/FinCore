namespace FinCore.Domain;

/// <summary>
/// One attempt against one endpoint. Kept forever: when a customer says "we never got the event",
/// this row is the answer - the status code their server returned, how long it took, and the
/// transport error when there was no status code at all.
/// </summary>
public sealed class WebhookDelivery : AuditableEntity
{
    private WebhookDelivery()
    {
    }

    public Guid WebhookEventId { get; private set; }

    public Guid WebhookEndpointId { get; private set; }

    public int Attempt { get; private set; }

    public int? StatusCode { get; private set; }

    public bool Succeeded { get; private set; }

    public string? Error { get; private set; }

    public int DurationMs { get; private set; }

    public static WebhookDelivery Record(
        Guid webhookEventId,
        Guid webhookEndpointId,
        int attempt,
        int? statusCode,
        string? error,
        int durationMs,
        DateTimeOffset now) => new()
        {
            WebhookEventId = webhookEventId,
            WebhookEndpointId = webhookEndpointId,
            Attempt = attempt,
            StatusCode = statusCode,
            Succeeded = statusCode is >= 200 and < 300,
            Error = string.IsNullOrWhiteSpace(error) ? null : Truncate(error.Trim(), 500),
            DurationMs = durationMs,
        };

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
