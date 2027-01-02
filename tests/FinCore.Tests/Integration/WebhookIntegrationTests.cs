using System.Net;
using FinCore.Api.Contracts;
using FinCore.Domain;
using Xunit;

namespace FinCore.Tests.Integration;

/// <summary>
/// Webhooks end to end: a customer registers a URL, money moves, the event is written in the same
/// transaction, and the dispatcher delivers it with a signature the receiver can verify.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class WebhookIntegrationTests(ApiHost host) : IClassFixture<ApiHost>
{
    private const string ReceiverUrl = "https://receiver.example.com/hooks";

    private async Task<(Session Session, WebhookEndpointCreatedResponse Endpoint)> EndpointAsync(
        params string[] eventTypes)
    {
        var session = await host.RegisterAsync();

        using var client = host.Authorized(session.Token);
        var response = await client.PostAsJsonAsync("/api/v1/webhooks", new
        {
            url = ReceiverUrl,
            description = "the test receiver",
            eventTypes = eventTypes.Length == 0 ? [WebhookEventTypes.Wildcard] : eventTypes,
        });

        response.EnsureSuccessStatusCode();
        return (session, (await response.Content.ReadFromJsonAsync<WebhookEndpointCreatedResponse>(ApiHost.Json))!);
    }

    /// <summary>A funded wallet, a transfer out of it, and the reference of the posting.</summary>
    private async Task<string> TransferAsync(Session session)
    {
        var wallet = await host.OpenWalletAsync(session, "EGP");
        await host.DepositAsync(session, wallet.Id, 100_000);

        var receiver = await host.RegisterAsync();
        var receiverWallet = await host.OpenWalletAsync(receiver, "EGP");

        var created = await host.TransferRawAsync(
            session, wallet.Id, receiverWallet.Id, 5_000, "EGP", Guid.NewGuid().ToString("N"));
        created.EnsureSuccessStatusCode();

        return (await created.Content.ReadFromJsonAsync<TransferResponse>(ApiHost.Json))!.Reference;
    }

    private async Task<List<WebhookEventResponse>> EventsAsync(Session session)
    {
        using var client = host.Authorized(session.Token);
        return (await client.GetFromJsonAsync<List<WebhookEventResponse>>("/api/v1/webhook-events", ApiHost.Json))!;
    }

    [SkippableFact]
    public async Task The_secret_is_returned_once_and_never_listed_again()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (session, created) = await EndpointAsync(WebhookEventTypes.TransferPosted);

        Assert.StartsWith("whsec_", created.Secret, StringComparison.Ordinal);
        Assert.Equal(ReceiverUrl, created.Url);
        Assert.Equal("Active", created.Status);

        using var client = host.Authorized(session.Token);
        string body = await client.GetStringAsync("/api/v1/webhooks");

        Assert.DoesNotContain(created.Secret, body, StringComparison.Ordinal);
        Assert.Contains(ReceiverUrl, body, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task A_loopback_url_is_refused_before_it_is_stored()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var session = await host.RegisterAsync();
        using var client = host.Authorized(session.Token);

        var response = await client.PostAsJsonAsync("/api/v1/webhooks", new
        {
            url = "http://169.254.169.254/latest/meta-data/",
            eventTypes = new[] { WebhookEventTypes.Wildcard },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("validation-failed", await ApiHost.ProblemCodeAsync(response));
    }

    [SkippableFact]
    public async Task An_unknown_event_type_is_refused()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var session = await host.RegisterAsync();
        using var client = host.Authorized(session.Token);

        var response = await client.PostAsJsonAsync("/api/v1/webhooks", new
        {
            url = ReceiverUrl,
            eventTypes = new[] { "transfer.postd" },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("validation-failed", await ApiProblemCode(response));
    }

    [SkippableFact]
    public async Task A_transfer_is_delivered_with_a_signature_the_receiver_can_verify()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        host.Webhooks.Reset();
        var (session, endpoint) = await EndpointAsync(WebhookEventTypes.TransferPosted);
        string reference = await TransferAsync(session);

        int handled = await host.DispatchWebhooksAsync();
        Assert.True(handled >= 1);

        var delivery = Assert.Single(DeliveriesFor(reference));
        Assert.Equal(ReceiverUrl, delivery.Url);
        Assert.Contains(reference, delivery.Body, StringComparison.Ordinal);
        Assert.Equal(WebhookEventTypes.TransferPosted, delivery.Header("X-FinCore-Event-Type"));
        Assert.Equal("1", delivery.Header("X-FinCore-Delivery-Attempt"));

        string signature = delivery.Header(WebhookSignature.HeaderName)!;
        Assert.True(
            WebhookSignature.Verify(endpoint.Secret, signature, delivery.Body, DateTimeOffset.UtcNow),
            "the signature the receiver got does not verify with the secret it was given");

        var postedEvents = (await EventsAsync(session))
            .Where(item => item.Type == WebhookEventTypes.TransferPosted)
            .ToList();
        var posted = Assert.Single(postedEvents);
        Assert.Equal("Delivered", posted.Status);
        Assert.Equal(1, posted.Attempts);
        Assert.NotNull(posted.DeliveredAt);

        var deliveries = await AttemptsForAsync(session, posted.Id);

        var attempt = Assert.Single(deliveries);
        Assert.Equal(200, attempt.StatusCode);
        Assert.True(attempt.Succeeded);
        Assert.Equal(endpoint.Id, attempt.WebhookEndpointId);
    }

    [SkippableFact]
    public async Task A_receiver_that_answers_500_is_retried_and_then_the_event_is_failed()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        host.Webhooks.Reset();
        var (session, _) = await EndpointAsync(WebhookEventTypes.TransferPosted);
        host.Webhooks.StatusCode = 500;

        await TransferAsync(session);
        await host.DispatchWebhooksAsync();

        var afterFirst = (await EventsAsync(session)).Single(item => item.Type == WebhookEventTypes.TransferPosted);
        Assert.Equal("Pending", afterFirst.Status);
        Assert.Equal(1, afterFirst.Attempts);
        Assert.Contains("500", afterFirst.LastError!, StringComparison.Ordinal);

        // Spend the rest of the retry budget without waiting out the backoff.
        for (int attempt = 2; attempt <= WebhookRetryPolicy.MaxAttempts; attempt++)
        {
            await host.MakeWebhookEventsDueAsync();
            await host.DispatchWebhooksAsync();
        }

        var exhausted = (await EventsAsync(session)).Single(item => item.Type == WebhookEventTypes.TransferPosted);
        Assert.Equal("Failed", exhausted.Status);
        Assert.Equal(WebhookRetryPolicy.MaxAttempts, exhausted.Attempts);
        Assert.Equal(WebhookRetryPolicy.MaxAttempts, (await AttemptsForAsync(session, exhausted.Id)).Count);
    }

    [SkippableFact]
    public async Task A_receiver_that_cannot_be_reached_records_the_transport_error()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        host.Webhooks.Reset();
        var (session, _) = await EndpointAsync(WebhookEventTypes.TransferPosted);
        host.Webhooks.Unreachable = true;

        await TransferAsync(session);
        await host.DispatchWebhooksAsync();

        var posted = (await EventsAsync(session)).Single(item => item.Type == WebhookEventTypes.TransferPosted);
        Assert.Equal("Pending", posted.Status);
        Assert.Contains("refused the connection", posted.LastError!, StringComparison.Ordinal);

        var deliveries = await AttemptsForAsync(session, posted.Id);

        var attempt = Assert.Single(deliveries);
        Assert.Null(attempt.StatusCode);
        Assert.False(attempt.Succeeded);
    }

    [SkippableFact]
    public async Task Redelivering_sends_the_event_again()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        host.Webhooks.Reset();
        var (session, _) = await EndpointAsync(WebhookEventTypes.TransferPosted);
        string reference = await TransferAsync(session);
        await host.DispatchWebhooksAsync();

        var posted = (await EventsAsync(session)).Single(item => item.Type == WebhookEventTypes.TransferPosted);
        Assert.Equal("Delivered", posted.Status);

        host.Webhooks.Reset();

        using var client = host.Authorized(session.Token);
        var accepted = await client.PostAsync($"/api/v1/webhook-events/{posted.Id}/redeliver", null);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);

        await host.DispatchWebhooksAsync();

        Assert.Single(DeliveriesFor(reference));
        Assert.Equal("Delivered", (await EventsAsync(session)).Single(item => item.Type == WebhookEventTypes.TransferPosted).Status);
    }

    [SkippableFact]
    public async Task Somebody_elses_endpoint_and_event_are_a_404()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        host.Webhooks.Reset();
        var (owner, endpoint) = await EndpointAsync(WebhookEventTypes.TransferPosted);
        await TransferAsync(owner);
        await host.DispatchWebhooksAsync();

        var posted = (await EventsAsync(owner)).Single(item => item.Type == WebhookEventTypes.TransferPosted);
        var stranger = await host.RegisterAsync();

        using var client = host.Authorized(stranger.Token);

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.DeleteAsync($"/api/v1/webhooks/{endpoint.Id}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsync($"/api/v1/webhook-events/{posted.Id}/redeliver", null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/v1/webhook-events/{posted.Id}/deliveries")).StatusCode);
    }

    [SkippableFact]
    public async Task Deleting_an_endpoint_stops_delivery()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        host.Webhooks.Reset();
        var (session, endpoint) = await EndpointAsync(WebhookEventTypes.TransferPosted);

        using var client = host.Authorized(session.Token);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/webhooks/{endpoint.Id}")).StatusCode);

        string reference = await TransferAsync(session);
        await host.DispatchWebhooksAsync();

        Assert.Empty(DeliveriesFor(reference));

        // The event is still written and still readable: the money moved, so the record exists.
        var posted = (await EventsAsync(session)).Single(item => item.Type == WebhookEventTypes.TransferPosted);
        Assert.Equal("Delivered", posted.Status);
    }

    [SkippableFact]
    public async Task Freezing_an_account_emits_an_event()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        host.Webhooks.Reset();
        var (session, _) = await EndpointAsync(WebhookEventTypes.AccountFrozen);
        var wallet = await host.OpenWalletAsync(session, "EGP");
        var admin = await host.PromoteToAdminAsync(await host.RegisterAsync());

        using (var adminClient = host.Authorized(admin.Token))
        {
            var freeze = await adminClient.PostAsync($"/api/v1/admin/accounts/{wallet.Id}/freeze", null);
            freeze.EnsureSuccessStatusCode();
        }

        await host.DispatchWebhooksAsync();

        var freezes = host.Webhooks.Deliveries
            .Where(delivery => delivery.Header("X-FinCore-Event-Type") == WebhookEventTypes.AccountFrozen
                && delivery.Body.Contains(wallet.Id.ToString(), StringComparison.Ordinal))
            .ToList();

        Assert.Single(freezes);
    }

    /// <summary>
    /// The deliveries the stub took for one posting. Scoped by the reference in the body, because
    /// every test in this collection shares one database and one stub: an unrelated event left
    /// pending by an earlier test is still a real event and will be delivered here too.
    /// </summary>
    private List<RecordedDelivery> DeliveriesFor(string reference) =>
        host.Webhooks.Deliveries.Where(delivery => delivery.Body.Contains(reference, StringComparison.Ordinal)).ToList();

    private async Task<List<WebhookDeliveryResponse>> AttemptsForAsync(Session session, Guid eventId)
    {
        using var client = host.Authorized(session.Token);
        return (await client.GetFromJsonAsync<List<WebhookDeliveryResponse>>(
            $"/api/v1/webhook-events/{eventId}/deliveries", ApiHost.Json))!;
    }

    private static async Task<string?> ApiProblemCode(HttpResponseMessage response) =>
        await ApiHost.ProblemCodeAsync(response);
}
