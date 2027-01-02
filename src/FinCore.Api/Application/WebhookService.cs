using System.Security.Cryptography;
using FinCore.Api.Common;
using FinCore.Api.Contracts;
using FinCore.Domain;
using FinCore.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FinCore.Api.Application;

/// <summary>
/// Managing a customer's receivers: create, list, delete, rotate the signing secret, read the
/// event and delivery logs, and replay an event by hand.
///
/// The secret is generated here and returned exactly once. Nothing in this service can read it
/// back: a list response carries the URL and the subscriptions, never the key.
/// </summary>
public sealed class WebhookService(
    AppDbContext dbContext,
    TimeProvider timeProvider,
    IOptions<WebhookOptions> options)
{
    private readonly WebhookOptions _options = options.Value;

    public async Task<(WebhookEndpoint? Endpoint, string? Secret, string? Error)> CreateAsync(
        Guid userId,
        CreateWebhookRequest request,
        CancellationToken cancellationToken)
    {
        int existing = await dbContext.WebhookEndpoints.CountAsync(
            endpoint => endpoint.UserId == userId && endpoint.Status == WebhookEndpointStatus.Active,
            cancellationToken);

        if (existing >= _options.MaxEndpointsPerUser)
        {
            return (null, null, ProblemCodes.TooManyWebhooks);
        }

        string secret = NewSecret();

        WebhookEndpoint endpoint;
        try
        {
            endpoint = WebhookEndpoint.Create(userId, request.Url, request.Description, secret, request.EventTypes);
        }
        catch (DomainException exception)
        {
            return (null, null, exception is DomainValidationException ? ProblemCodes.ValidationFailed : ProblemCodes.NotFound);
        }

        dbContext.WebhookEndpoints.Add(endpoint);
        AuditLog.Record(
            dbContext,
            userId,
            AuditActions.WebhookCreated,
            "webhook",
            endpoint.Url,
            $"Registered a webhook for {string.Join(", ", endpoint.EventTypes)}.");
        await dbContext.SaveChangesAsync(cancellationToken);

        return (endpoint, secret, null);
    }

    public async Task<IReadOnlyList<WebhookEndpoint>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
        await dbContext.WebhookEndpoints
            .AsNoTracking()
            .Where(endpoint => endpoint.UserId == userId)
            .OrderBy(endpoint => endpoint.CreatedAt)
            .ToListAsync(cancellationToken);

    public async Task<string?> DeleteAsync(Guid userId, Guid endpointId, CancellationToken cancellationToken)
    {
        var endpoint = await dbContext.WebhookEndpoints.SingleOrDefaultAsync(
            candidate => candidate.Id == endpointId && candidate.UserId == userId,
            cancellationToken);

        if (endpoint is null)
        {
            return ProblemCodes.NotFound;
        }

        dbContext.WebhookEndpoints.Remove(endpoint);
        AuditLog.Record(
            dbContext,
            userId,
            AuditActions.WebhookDeleted,
            "webhook",
            endpoint.Url,
            "Deleted a webhook endpoint; deliveries to it stop immediately.");
        await dbContext.SaveChangesAsync(cancellationToken);
        return null;
    }

    public async Task<(WebhookEndpoint? Endpoint, string? Secret, string? Error)> RotateSecretAsync(
        Guid userId,
        Guid endpointId,
        CancellationToken cancellationToken)
    {
        var endpoint = await dbContext.WebhookEndpoints.SingleOrDefaultAsync(
            candidate => candidate.Id == endpointId && candidate.UserId == userId,
            cancellationToken);

        if (endpoint is null)
        {
            return (null, null, ProblemCodes.NotFound);
        }

        string secret = NewSecret();
        endpoint.RotateSecret(secret);
        AuditLog.Record(
            dbContext,
            userId,
            AuditActions.WebhookSecretRotated,
            "webhook",
            endpoint.Url,
            "Rotated the signing secret; the previous secret no longer signs anything.");
        await dbContext.SaveChangesAsync(cancellationToken);

        return (endpoint, secret, null);
    }

    public async Task<IReadOnlyList<WebhookEvent>> ListEventsAsync(
        Guid userId,
        string? status,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = dbContext.WebhookEvents
            .AsNoTracking()
            .Where(webhookEvent => webhookEvent.UserId == userId);

        if (Enum.TryParse<WebhookEventStatus>(status, ignoreCase: true, out var parsedStatus)
            && Enum.IsDefined(parsedStatus))
        {
            query = query.Where(webhookEvent => webhookEvent.Status == parsedStatus);
        }

        return await query
            .OrderByDescending(webhookEvent => webhookEvent.CreatedAt)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<WebhookDelivery>?> ListDeliveriesAsync(
        Guid userId,
        Guid eventId,
        CancellationToken cancellationToken)
    {
        bool owns = await dbContext.WebhookEvents
            .AsNoTracking()
            .AnyAsync(webhookEvent => webhookEvent.Id == eventId && webhookEvent.UserId == userId, cancellationToken);

        if (!owns)
        {
            return null;
        }

        return await dbContext.WebhookDeliveries
            .AsNoTracking()
            .Where(delivery => delivery.WebhookEventId == eventId)
            .OrderBy(delivery => delivery.Attempt)
            .ThenBy(delivery => delivery.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Puts a delivered or failed event back in the queue. The attempt counter starts again, and
    /// the old delivery rows stay: a replay is an extra attempt, not a rewrite of history.
    /// </summary>
    public async Task<(WebhookEvent? Event, string? Error)> RedeliverAsync(
        Guid userId,
        Guid eventId,
        CancellationToken cancellationToken)
    {
        var webhookEvent = await dbContext.WebhookEvents.SingleOrDefaultAsync(
            candidate => candidate.Id == eventId && candidate.UserId == userId,
            cancellationToken);

        if (webhookEvent is null)
        {
            return (null, ProblemCodes.NotFound);
        }

        webhookEvent.Requeue(timeProvider.GetUtcNow());
        await dbContext.SaveChangesAsync(cancellationToken);
        return (webhookEvent, null);
    }

    /// <summary>256 bits, prefixed so a leaked string is recognisable as a signing secret.</summary>
    public static string NewSecret() =>
        "whsec_" + Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static WebhookEndpointResponse ToResponse(WebhookEndpoint endpoint) => new(
        endpoint.Id,
        endpoint.Url,
        endpoint.Description,
        endpoint.EventTypes,
        endpoint.Status.ToString(),
        endpoint.CreatedAt);

    public static WebhookEndpointCreatedResponse ToCreatedResponse(WebhookEndpoint endpoint, string secret) => new(
        endpoint.Id,
        endpoint.Url,
        endpoint.Description,
        endpoint.EventTypes,
        endpoint.Status.ToString(),
        endpoint.CreatedAt,
        secret);

    public static WebhookEventResponse ToResponse(WebhookEvent webhookEvent) => new(
        webhookEvent.Id,
        webhookEvent.Type,
        webhookEvent.Status.ToString(),
        webhookEvent.Attempts,
        webhookEvent.CreatedAt,
        webhookEvent.NextAttemptAt,
        webhookEvent.DeliveredAt,
        webhookEvent.LastError,
        webhookEvent.Payload);

    public static WebhookDeliveryResponse ToResponse(WebhookDelivery delivery) => new(
        delivery.Id,
        delivery.WebhookEndpointId,
        delivery.Attempt,
        delivery.StatusCode,
        delivery.Succeeded,
        delivery.Error,
        delivery.DurationMs,
        delivery.CreatedAt);
}
