using FinCore.Domain;
using Xunit;

namespace FinCore.Tests.Unit;

/// <summary>
/// The rules around a delivery: where it may go, how often it is retried, when an event is
/// finished, and what an endpoint is subscribed to.
/// </summary>
[Trait("Category", "Unit")]
public sealed class WebhookPolicyTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_public_https_url_is_accepted()
    {
        Assert.Equal("https://receiver.example.com/hooks", WebhookUrl.Normalise("https://receiver.example.com/hooks"));
    }

    [Theory]
    [InlineData("http://localhost:5080/hooks")]
    [InlineData("http://127.0.0.1/hooks")]
    [InlineData("http://10.0.0.5/hooks")]
    [InlineData("http://172.16.4.4/hooks")]
    [InlineData("http://192.168.1.10/hooks")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://[::1]/hooks")]
    [InlineData("http://api.internal/hooks")]
    [InlineData("http://printer.local/hooks")]
    public void A_loopback_private_or_link_local_host_is_refused(string url)
    {
        // 169.254.169.254 is the cloud metadata endpoint: the reason this check exists at all.
        Assert.Throws<DomainValidationException>(() => WebhookUrl.Normalise(url));
    }

    [Theory]
    [InlineData("ftp://receiver.example.com/hooks")]
    [InlineData("/hooks")]
    [InlineData("not a url")]
    [InlineData("")]
    public void A_url_that_is_not_absolute_http_is_refused(string url)
    {
        Assert.Throws<DomainValidationException>(() => WebhookUrl.Normalise(url));
    }

    [Fact]
    public void The_retry_budget_grows_and_then_stops()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), WebhookRetryPolicy.DelayAfter(1));
        Assert.Equal(TimeSpan.FromMinutes(5), WebhookRetryPolicy.DelayAfter(2));
        Assert.Equal(TimeSpan.FromMinutes(30), WebhookRetryPolicy.DelayAfter(3));
        Assert.Equal(TimeSpan.FromHours(2), WebhookRetryPolicy.DelayAfter(4));
        Assert.Equal(TimeSpan.FromHours(6), WebhookRetryPolicy.DelayAfter(5));

        Assert.Equal(Now.AddMinutes(1), WebhookRetryPolicy.NextAttemptAfter(1, Now));
        Assert.Null(WebhookRetryPolicy.NextAttemptAfter(WebhookRetryPolicy.MaxAttempts, Now));
    }

    [Fact]
    public void An_endpoint_subscribes_to_the_types_it_named()
    {
        var endpoint = WebhookEndpoint.Create(
            Guid.CreateVersion7(),
            "https://receiver.example.com/hooks",
            "test",
            "whsec_x",
            [WebhookEventTypes.TransferPosted]);

        Assert.True(endpoint.SubscribesTo(WebhookEventTypes.TransferPosted));
        Assert.False(endpoint.SubscribesTo(WebhookEventTypes.DepositPosted));
    }

    [Fact]
    public void The_wildcard_subscribes_to_everything()
    {
        var endpoint = WebhookEndpoint.Create(
            Guid.CreateVersion7(),
            "https://receiver.example.com/hooks",
            null,
            "whsec_x",
            [WebhookEventTypes.Wildcard]);

        Assert.All(WebhookEventTypes.All, type => Assert.True(endpoint.SubscribesTo(type)));
    }

    [Fact]
    public void A_disabled_endpoint_subscribes_to_nothing()
    {
        var endpoint = WebhookEndpoint.Create(
            Guid.CreateVersion7(),
            "https://receiver.example.com/hooks",
            null,
            "whsec_x",
            [WebhookEventTypes.Wildcard]);

        endpoint.Disable();

        Assert.False(endpoint.SubscribesTo(WebhookEventTypes.TransferPosted));
    }

    [Fact]
    public void An_unknown_event_type_is_refused_rather_than_stored()
    {
        var error = Assert.Throws<DomainValidationException>(() => WebhookEndpoint.Create(
            Guid.CreateVersion7(),
            "https://receiver.example.com/hooks",
            null,
            "whsec_x",
            ["transfer.postd"]));

        Assert.Contains("transfer.postd", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_endpoint_with_no_types_is_refused()
    {
        Assert.Throws<DomainValidationException>(() => WebhookEndpoint.Create(
            Guid.CreateVersion7(),
            "https://receiver.example.com/hooks",
            null,
            "whsec_x",
            []));
    }

    [Fact]
    public void A_new_event_is_pending_and_due_immediately()
    {
        var webhookEvent = WebhookEvent.Enqueue(Guid.CreateVersion7(), Guid.CreateVersion7(), WebhookEventTypes.TransferPosted, "{}", Now);

        Assert.Equal(WebhookEventStatus.Pending, webhookEvent.Status);
        Assert.Equal(0, webhookEvent.Attempts);
        Assert.Equal(Now, webhookEvent.NextAttemptAt);
    }

    [Fact]
    public void A_failure_schedules_a_retry_and_keeps_the_reason()
    {
        var webhookEvent = WebhookEvent.Enqueue(Guid.CreateVersion7(), Guid.CreateVersion7(), WebhookEventTypes.TransferPosted, "{}", Now);

        webhookEvent.RecordFailure("The endpoint answered 503.", Now);

        Assert.Equal(WebhookEventStatus.Pending, webhookEvent.Status);
        Assert.Equal(1, webhookEvent.Attempts);
        Assert.Equal(Now.AddMinutes(1), webhookEvent.NextAttemptAt);
        Assert.Contains("503", webhookEvent.LastError!, StringComparison.Ordinal);
    }

    [Fact]
    public void The_last_failure_marks_the_event_failed_and_parks_it()
    {
        var webhookEvent = WebhookEvent.Enqueue(Guid.CreateVersion7(), Guid.CreateVersion7(), WebhookEventTypes.TransferPosted, "{}", Now);

        for (int attempt = 1; attempt <= WebhookRetryPolicy.MaxAttempts; attempt++)
        {
            webhookEvent.RecordFailure("down", Now);
        }

        Assert.Equal(WebhookEventStatus.Failed, webhookEvent.Status);
        Assert.Equal(WebhookRetryPolicy.MaxAttempts, webhookEvent.Attempts);
        Assert.Equal(DateTimeOffset.MaxValue, webhookEvent.NextAttemptAt);
    }

    [Fact]
    public void A_success_closes_the_event()
    {
        var webhookEvent = WebhookEvent.Enqueue(Guid.CreateVersion7(), Guid.CreateVersion7(), WebhookEventTypes.TransferPosted, "{}", Now);
        webhookEvent.RecordFailure("down", Now);

        webhookEvent.RecordSuccess(Now.AddMinutes(2));

        Assert.Equal(WebhookEventStatus.Delivered, webhookEvent.Status);
        Assert.Equal(Now.AddMinutes(2), webhookEvent.DeliveredAt);
        Assert.Null(webhookEvent.LastError);
    }

    [Fact]
    public void A_manual_redelivery_starts_the_budget_again()
    {
        var webhookEvent = WebhookEvent.Enqueue(Guid.CreateVersion7(), Guid.CreateVersion7(), WebhookEventTypes.TransferPosted, "{}", Now);
        webhookEvent.RecordSuccess(Now);

        webhookEvent.Requeue(Now.AddHours(1));

        Assert.Equal(WebhookEventStatus.Pending, webhookEvent.Status);
        Assert.Equal(0, webhookEvent.Attempts);
        Assert.Equal(Now.AddHours(1), webhookEvent.NextAttemptAt);
        Assert.Null(webhookEvent.DeliveredAt);
    }
}
