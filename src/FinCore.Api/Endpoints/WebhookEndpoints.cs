using FinCore.Api.Application;
using FinCore.Api.Common;
using FinCore.Api.Contracts;

namespace FinCore.Api.Endpoints;

public static class WebhookEndpoints
{
    public static IEndpointRouteBuilder MapWebhookEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/webhooks").WithTags("Webhooks");

        group.MapPost("/", async (
            CreateWebhookRequest request,
            HttpContext http,
            WebhookService webhooks,
            CancellationToken ct) =>
        {
            if (Validation.Validate(request, http) is { } invalid)
            {
                return invalid;
            }

            if (http.User.UserId() is not { } userId)
            {
                return Problems.Create(http, StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized,
                    "A valid token is required.");
            }

            var (endpoint, secret, error) = await webhooks.CreateAsync(userId, request, ct);
            return error is not null
                ? ProblemMapping.ToResult(http, error)
                : Results.Created($"/api/v1/webhooks/{endpoint!.Id}", WebhookService.ToCreatedResponse(endpoint, secret!));
        })
        .WithName("CreateWebhook")
        .WithSummary("Register a URL to receive signed events (the signing secret is returned once)")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.WritePolicy)
        .Produces<WebhookEndpointCreatedResponse>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/", async (
            HttpContext http,
            WebhookService webhooks,
            CancellationToken ct) =>
        {
            if (http.User.UserId() is not { } userId)
            {
                return Problems.Create(http, StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized,
                    "A valid token is required.");
            }

            var endpoints = await webhooks.ListAsync(userId, ct);
            return Results.Ok(endpoints.Select(WebhookService.ToResponse).ToList());
        })
        .WithName("ListWebhooks")
        .WithSummary("List your endpoints (never their secrets)")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<List<WebhookEndpointResponse>>();

        group.MapDelete("/{endpointId:guid}", async (
            Guid endpointId,
            HttpContext http,
            WebhookService webhooks,
            CancellationToken ct) =>
        {
            if (http.User.UserId() is not { } userId)
            {
                return Problems.Create(http, StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized,
                    "A valid token is required.");
            }

            string? error = await webhooks.DeleteAsync(userId, endpointId, ct);
            return error is not null
                ? ProblemMapping.ToResult(http, error)
                : Results.NoContent();
        })
        .WithName("DeleteWebhook")
        .WithSummary("Stop sending events to this endpoint")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.WritePolicy)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{endpointId:guid}/rotate-secret", async (
            Guid endpointId,
            HttpContext http,
            WebhookService webhooks,
            CancellationToken ct) =>
        {
            if (http.User.UserId() is not { } userId)
            {
                return Problems.Create(http, StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized,
                    "A valid token is required.");
            }

            var (endpoint, secret, error) = await webhooks.RotateSecretAsync(userId, endpointId, ct);
            return error is not null
                ? ProblemMapping.ToResult(http, error)
                : Results.Ok(new WebhookSecretResponse(endpoint!.Id, secret!));
        })
        .WithName("RotateWebhookSecret")
        .WithSummary("Replace the signing secret and return the new one once")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.WritePolicy)
        .Produces<WebhookSecretResponse>()
        .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapGet("/api/v1/webhook-events", async (
            string? status,
            int? limit,
            HttpContext http,
            WebhookService webhooks,
            CancellationToken ct) =>
        {
            if (http.User.UserId() is not { } userId)
            {
                return Problems.Create(http, StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized,
                    "A valid token is required.");
            }

            var events = await webhooks.ListEventsAsync(userId, status, limit ?? 20, ct);
            return Results.Ok(events.Select(WebhookService.ToResponse).ToList());
        })
        .WithTags("Webhooks")
        .WithName("ListWebhookEvents")
        .WithSummary("The events written for you, with their delivery state")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<List<WebhookEventResponse>>();

        app.MapGet("/api/v1/webhook-events/{eventId:guid}/deliveries", async (
            Guid eventId,
            HttpContext http,
            WebhookService webhooks,
            CancellationToken ct) =>
        {
            if (http.User.UserId() is not { } userId)
            {
                return Problems.Create(http, StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized,
                    "A valid token is required.");
            }

            var deliveries = await webhooks.ListDeliveriesAsync(userId, eventId, ct);
            return deliveries is null
                ? ProblemMapping.ToResult(http, ProblemCodes.NotFound)
                : Results.Ok(deliveries.Select(WebhookService.ToResponse).ToList());
        })
        .WithTags("Webhooks")
        .WithName("ListWebhookDeliveries")
        .WithSummary("Every attempt made for one event, with the status code the receiver returned")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<List<WebhookDeliveryResponse>>()
        .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapPost("/api/v1/webhook-events/{eventId:guid}/redeliver", async (
            Guid eventId,
            HttpContext http,
            WebhookService webhooks,
            CancellationToken ct) =>
        {
            if (http.User.UserId() is not { } userId)
            {
                return Problems.Create(http, StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized,
                    "A valid token is required.");
            }

            var (webhookEvent, error) = await webhooks.RedeliverAsync(userId, eventId, ct);
            return error is not null
                ? ProblemMapping.ToResult(http, error)
                : Results.Accepted($"/api/v1/webhook-events/{eventId}", WebhookService.ToResponse(webhookEvent!));
        })
        .WithTags("Webhooks")
        .WithName("RedeliverWebhookEvent")
        .WithSummary("Put an event back in the delivery queue")
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitingExtensions.WritePolicy)
        .Produces<WebhookEventResponse>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }
}
