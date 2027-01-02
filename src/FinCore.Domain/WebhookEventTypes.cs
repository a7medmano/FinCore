namespace FinCore.Domain;

/// <summary>
/// The event types this API emits. They are strings, not an enum, because a webhook payload is a
/// public contract: renaming a C# enum member must not silently rename what a customer's server
/// receives. Each constant is part of that contract and changing one is a breaking change.
/// </summary>
public static class WebhookEventTypes
{
    public const string TransferPosted = "transfer.posted";
    public const string DepositPosted = "deposit.posted";
    public const string WithdrawalPosted = "withdrawal.posted";
    public const string TransferReversed = "transfer.reversed";
    public const string AccountFrozen = "account.frozen";
    public const string AccountUnfrozen = "account.unfrozen";

    /// <summary>Every type an endpoint may subscribe to.</summary>
    public static readonly string[] All =
    [
        TransferPosted,
        DepositPosted,
        WithdrawalPosted,
        TransferReversed,
        AccountFrozen,
        AccountUnfrozen,
    ];

    /// <summary>A subscription may name one type, or <c>*</c> for everything.</summary>
    public const string Wildcard = "*";

    public static bool IsKnown(string eventType) =>
        string.Equals(eventType, Wildcard, StringComparison.Ordinal)
        || All.Contains(eventType, StringComparer.Ordinal);
}
