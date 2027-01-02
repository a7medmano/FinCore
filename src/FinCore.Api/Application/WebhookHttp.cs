namespace FinCore.Api.Application;

/// <summary>
/// The named <see cref="HttpClient"/> every delivery goes through. It is named rather than newed
/// so a test can swap its handler, and so one place owns the rules that matter for webhooks:
/// no redirect following (a 302 to an internal address would defeat the URL check) and a short
/// timeout (a receiver that hangs must not hold a delivery slot).
/// </summary>
public static class WebhookHttp
{
    public const string ClientName = "fincore-webhooks";
}
