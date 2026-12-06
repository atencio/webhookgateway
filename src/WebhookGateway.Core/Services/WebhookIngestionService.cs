using Microsoft.Extensions.Logging;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Models;

namespace WebhookGateway.Core.Services;

/// <summary>
/// Caso de uso de ingesta: idempotencia + encolado. No toca PostgreSQL para mantener la ruta
/// caliente en dos round-trips a Redis (SET NX + XADD).
/// </summary>
public sealed class WebhookIngestionService(
    IIdempotencyStore idempotencyStore,
    IEventQueue queue,
    IGatewayMetrics metrics,
    TimeProvider clock,
    ILogger<WebhookIngestionService> logger)
{
    public async Task<IngestionResult> IngestAsync(
        string source, string idempotencyKey, string payload, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentNullException.ThrowIfNull(payload);
        ct.ThrowIfCancellationRequested();

        // Sección crítica reserva+encolado: se ejecuta con CancellationToken.None a propósito.
        // Si el cliente aborta entre ambos pasos quedaría una llave reservada sin evento en cola.
        var eventId = Guid.NewGuid();
        var reservation = await idempotencyStore.TryReserveAsync(source, idempotencyKey, eventId, CancellationToken.None);

        if (!reservation.IsNew)
        {
            metrics.DuplicateDetected(source);
            logger.LogInformation("Duplicate webhook ignored. Source={Source} IdempotencyKey={IdempotencyKey} EventId={EventId}",
                source, idempotencyKey, reservation.EventId);
            return new IngestionResult(reservation.EventId, IsDuplicate: true);
        }

        var webhookEvent = new WebhookEvent(eventId, source, payload, idempotencyKey, clock.GetUtcNow().UtcDateTime);

        try
        {
            await queue.EnqueueAsync(webhookEvent, CancellationToken.None);
        }
        catch
        {
            await ReleaseQuietlyAsync(source, idempotencyKey);
            throw;
        }

        metrics.WebhookReceived(source);
        return new IngestionResult(eventId, IsDuplicate: false);
    }

    private async Task ReleaseQuietlyAsync(string source, string key)
    {
        try
        {
            await idempotencyStore.ReleaseAsync(source, key, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not release idempotency key after enqueue failure. Source={Source}", source);
        }
    }
}
