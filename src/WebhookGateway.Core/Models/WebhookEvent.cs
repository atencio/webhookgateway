namespace WebhookGateway.Core.Models;

/// <summary>Evento recibido por el gateway, tal como viaja por el stream.</summary>
public sealed record WebhookEvent(
    Guid EventId,
    string Source,
    string Payload,
    string IdempotencyKey,
    DateTime ReceivedAtUtc);

/// <summary>
/// Mensaje leído del stream. Si la entrada está corrupta, <see cref="Event"/> es null
/// y <see cref="ParseError"/> explica el motivo.
/// </summary>
public sealed record QueuedMessage(string StreamId, WebhookEvent? Event, string? ParseError = null);

public readonly record struct IdempotencyReservation(bool IsNew, Guid EventId);

public readonly record struct IngestionResult(Guid EventId, bool IsDuplicate);
