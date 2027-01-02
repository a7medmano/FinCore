using System.Diagnostics;
using System.Globalization;
using System.Text;
using FinCore.Domain;
using FinCore.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FinCore.Api.Application;

/// <summary>
/// The loop that turns the outbox into HTTP requests.
///
/// It claims the events that are due, sends each one to every active endpoint that subscribed to
/// its type, records one delivery row per attempt, and decides the event's next state. A round
/// that throws is logged and the loop carries on: a dispatcher that dies on one bad receiver would
/// stop every customer's events.
///
/// Deliveries are at-least-once. A crash between the send and the save means the receiver gets the
/// event twice, which is why every payload carries an <c>id</c> and receivers are told to dedupe
/// on it (docs/api-contract.md).
/// </summary>
public sealed class WebhookDispatcher(
    IServiceScopeFactory scopeFactory,
    IOptions<WebhookOptions> options,
    ILogger<WebhookDispatcher> logger) : BackgroundService
{
    private readonly WebhookOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.DispatcherEnabled)
        {
            logger.LogInformation("The webhook dispatcher is disabled by configuration.");
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.DispatcherIntervalSeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                int delivered = await DispatchDueAsync(stoppingToken);
                if (delivered > 0)
                {
                    logger.LogInformation("Webhook dispatcher handled {Count} event(s).", delivered);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "The webhook dispatcher failed a round; it will try again.");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// One round. Public so a test can drive a delivery without waiting for the timer, and so an
    /// operator can force a round from a maintenance job if the loop is ever wedged.
    /// </summary>
    public async Task<int> DispatchDueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;

        var dbContext = services.GetRequiredService<AppDbContext>();
        var timeProvider = services.GetRequiredService<TimeProvider>();
        var httpClient = services.GetRequiredService<IHttpClientFactory>().CreateClient(WebhookHttp.ClientName);

        var now = timeProvider.GetUtcNow();

        var due = await dbContext.WebhookEvents
            .Where(webhookEvent => webhookEvent.Status == WebhookEventStatus.Pending
                && webhookEvent.NextAttemptAt <= now)
            .OrderBy(webhookEvent => webhookEvent.NextAttemptAt)
            .Take(Math.Max(1, _options.BatchSize))
            .ToListAsync(cancellationToken);

        if (due.Count == 0)
        {
            return 0;
        }

        var owners = due.Select(webhookEvent => webhookEvent.UserId).Distinct().ToArray();

        var endpoints = await dbContext.WebhookEndpoints
            .Where(endpoint => owners.Contains(endpoint.UserId) && endpoint.Status == WebhookEndpointStatus.Active)
            .ToListAsync(cancellationToken);

        foreach (var webhookEvent in due)
        {
            var targets = endpoints
                .Where(endpoint => endpoint.UserId == webhookEvent.UserId && endpoint.SubscribesTo(webhookEvent.Type))
                .ToList();

            // Nobody is listening: the event is complete, not stuck. Recording it as delivered
            // keeps the queue honest, and the payload stays in the log for the customer to read.
            if (targets.Count == 0)
            {
                webhookEvent.RecordSuccess(now);
                continue;
            }

            int attempt = webhookEvent.Attempts + 1;
            string? firstError = null;
            bool anyFailed = false;

            foreach (var endpoint in targets)
            {
                var (statusCode, error, durationMs) = await SendAsync(
                    httpClient, endpoint, webhookEvent, attempt, now, cancellationToken);

                var delivery = WebhookDelivery.Record(
                    webhookEvent.Id, endpoint.Id, attempt, statusCode, error, durationMs, now);

                dbContext.WebhookDeliveries.Add(delivery);

                if (!delivery.Succeeded)
                {
                    anyFailed = true;
                    firstError ??= delivery.Error ?? $"The endpoint answered {statusCode}.";
                }
            }

            if (anyFailed)
            {
                webhookEvent.RecordFailure(firstError ?? "The delivery failed.", now);
                logger.LogWarning(
                    "Delivery of {EventId} ({Type}) failed on attempt {Attempt}: {Error}",
                    webhookEvent.Id,
                    webhookEvent.Type,
                    attempt,
                    firstError);
            }
            else
            {
                webhookEvent.RecordSuccess(now);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return due.Count;
    }

    private async Task<(int? StatusCode, string? Error, int DurationMs)> SendAsync(
        HttpClient httpClient,
        WebhookEndpoint endpoint,
        WebhookEvent webhookEvent,
        int attempt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        long started = Stopwatch.GetTimestamp();

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.Url)
            {
                Content = new StringContent(webhookEvent.Payload, Encoding.UTF8, "application/json"),
            };

            request.Headers.TryAddWithoutValidation(
                WebhookSignature.HeaderName,
                WebhookSignature.Sign(endpoint.Secret, now, webhookEvent.Payload));
            request.Headers.TryAddWithoutValidation("X-FinCore-Event-Id", webhookEvent.Id.ToString());
            request.Headers.TryAddWithoutValidation("X-FinCore-Event-Type", webhookEvent.Type);
            request.Headers.TryAddWithoutValidation(
                "X-FinCore-Delivery-Attempt",
                attempt.ToString(CultureInfo.InvariantCulture));

            using var response = await httpClient.SendAsync(request, cancellationToken);
            int statusCode = (int)response.StatusCode;

            string? error = statusCode is >= 200 and < 300
                ? null
                : $"The endpoint answered {statusCode}.";

            return (statusCode, error, ElapsedMs(started));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The host is stopping, not the receiver failing: this attempt is not counted.
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            return (null, exception.Message, ElapsedMs(started));
        }
    }

    private static int ElapsedMs(long started) => (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
