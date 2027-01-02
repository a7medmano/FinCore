namespace FinCore.Api.Application;

/// <summary>Bound from the <c>Webhooks</c> configuration section.</summary>
public sealed class WebhookOptions
{
    public const string SectionName = "Webhooks";

    /// <summary>
    /// The dispatcher is a background loop over the outbox. Tests turn it off and call the same
    /// <c>DispatchDueAsync</c> the loop calls, so a delivery test is deterministic instead of
    /// racing a timer.
    /// </summary>
    public bool DispatcherEnabled { get; set; } = true;

    public int DispatcherIntervalSeconds { get; set; } = 10;

    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>How many endpoints one customer may register. A cap, not a business rule.</summary>
    public int MaxEndpointsPerUser { get; set; } = 10;

    /// <summary>Events claimed per round, so one slow receiver cannot starve the rest.</summary>
    public int BatchSize { get; set; } = 20;
}
