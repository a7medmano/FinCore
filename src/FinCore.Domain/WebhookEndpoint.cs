namespace FinCore.Domain;

public enum WebhookEndpointStatus
{
    Active,
    Disabled,
}

/// <summary>
/// A customer's receiver: a URL, a signing secret, and the event types they care about.
///
/// The secret is stored because the server has to compute an HMAC with it on every delivery, and
/// it is returned exactly once, when the endpoint is created or rotated - the same bargain Stripe
/// makes. It is never in a list response, so a stolen token cannot harvest the secrets of every
/// endpoint a customer has.
/// </summary>
public sealed class WebhookEndpoint : AuditableEntity
{
    private WebhookEndpoint()
    {
    }

    public Guid UserId { get; private set; }

    public string Url { get; private set; } = null!;

    public string? Description { get; private set; }

    /// <summary>Shown once. Used to sign every delivery to this URL.</summary>
    public string Secret { get; private set; } = null!;

    /// <summary>Event types, or a single <c>*</c> for everything.</summary>
    public List<string> EventTypes { get; private set; } = [];

    public WebhookEndpointStatus Status { get; private set; }

    public static WebhookEndpoint Create(
        Guid userId,
        string url,
        string? description,
        string secret,
        IEnumerable<string> eventTypes)
    {
        var types = NormaliseTypes(eventTypes);

        return new WebhookEndpoint
        {
            UserId = userId,
            Url = WebhookUrl.Normalise(url),
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            Secret = secret,
            EventTypes = types,
            Status = WebhookEndpointStatus.Active,
        };
    }

    public void RotateSecret(string secret) => Secret = secret;

    public void Disable() => Status = WebhookEndpointStatus.Disabled;

    /// <summary>Whether this endpoint asked for the given type.</summary>
    public bool SubscribesTo(string eventType) =>
        Status == WebhookEndpointStatus.Active
        && EventTypes.Any(configured =>
            string.Equals(configured, WebhookEventTypes.Wildcard, StringComparison.Ordinal)
            || string.Equals(configured, eventType, StringComparison.Ordinal));

    /// <summary>
    /// Unknown types are refused rather than stored: an endpoint that subscribes to a typo would
    /// silently never fire, and the customer would find out during an incident.
    /// </summary>
    private static List<string> NormaliseTypes(IEnumerable<string> eventTypes)
    {
        var requested = eventTypes
            .Where(type => !string.IsNullOrWhiteSpace(type))
            .Select(type => type.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (requested.Count == 0)
        {
            throw new DomainValidationException("Subscribe to at least one event type, or to \"*\" for all of them.");
        }

        var unknown = requested.Where(type => !WebhookEventTypes.IsKnown(type)).ToList();
        if (unknown.Count > 0)
        {
            throw new DomainValidationException(
                $"Unknown event type(s): {string.Join(", ", unknown)}. Known types are {string.Join(", ", WebhookEventTypes.All)}.");
        }

        return requested;
    }
}
