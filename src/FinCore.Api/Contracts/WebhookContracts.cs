using System.ComponentModel.DataAnnotations;
using FinCore.Domain;

namespace FinCore.Api.Contracts;

public sealed record CreateWebhookRequest(
    [property: Required, MaxLength(WebhookUrl.MaxLength)] string Url,
    [property: MaxLength(200)] string? Description,
    [property: Required, MinLength(1)] IReadOnlyList<string> EventTypes);

public sealed record WebhookEndpointResponse(
    Guid Id,
    string Url,
    string? Description,
    IReadOnlyList<string> EventTypes,
    string Status,
    DateTimeOffset CreatedAt);

/// <summary>
/// The one response that carries the signing secret. It is returned at creation and on rotation,
/// and never again - a customer who loses it rotates it, which is a deliberate, visible act.
/// </summary>
public sealed record WebhookEndpointCreatedResponse(
    Guid Id,
    string Url,
    string? Description,
    IReadOnlyList<string> EventTypes,
    string Status,
    DateTimeOffset CreatedAt,
    string Secret);

public sealed record WebhookSecretResponse(Guid Id, string Secret);

public sealed record WebhookEventResponse(
    Guid Id,
    string Type,
    string Status,
    int Attempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset NextAttemptAt,
    DateTimeOffset? DeliveredAt,
    string? LastError,
    string Payload);

public sealed record WebhookDeliveryResponse(
    Guid Id,
    Guid WebhookEndpointId,
    int Attempt,
    int? StatusCode,
    bool Succeeded,
    string? Error,
    int DurationMs,
    DateTimeOffset AttemptedAt);
