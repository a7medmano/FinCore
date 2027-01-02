namespace FinCore.Domain;

/// <summary>
/// How hard a delivery is retried. The delays grow so a receiver that is down for a minute gets a
/// second chance quickly, and one that is down for an afternoon does not get hammered: five
/// attempts spread over about nine hours, then the event is marked Failed and stays in the log
/// with the reason, where an operator can see it and replay it by hand.
/// </summary>
public static class WebhookRetryPolicy
{
    public const int MaxAttempts = 5;

    private static readonly TimeSpan[] Delays =
    [
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(2),
        TimeSpan.FromHours(6),
    ];

    /// <summary>The wait after the given attempt number (1 for the first failure).</summary>
    public static TimeSpan DelayAfter(int attempt) =>
        attempt < 1 ? Delays[0] : Delays[Math.Min(attempt, Delays.Length) - 1];

    /// <summary>
    /// When the next attempt is due, or null when the budget is spent. <paramref name="attemptsMade"/>
    /// is the number of attempts already recorded, including the one that just failed.
    /// </summary>
    public static DateTimeOffset? NextAttemptAfter(int attemptsMade, DateTimeOffset now) =>
        attemptsMade >= MaxAttempts ? null : now + DelayAfter(attemptsMade);
}
