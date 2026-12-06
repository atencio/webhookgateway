using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Models;
using WebhookGateway.Core.Options;

namespace WebhookGateway.Infrastructure.Processing;

public enum ProcessingOutcome
{
    Succeeded,
    DeadLettered,

    /// <summary>Circuito abierto: no se hizo ACK ni DLQ; el mensaje sigue pendiente y se reintentará.</summary>
    Deferred
}

/// <summary>Procesa un mensaje: reintentos Polly → éxito (ACK) o DLQ (+ACK).</summary>
public sealed class EventProcessingService(
    IWebhookProcessor processor,
    IDeadLetterRepository deadLetters,
    IEventQueue queue,
    ResiliencePipeline pipeline,
    IGatewayMetrics metrics,
    TimeProvider clock,
    ILogger<EventProcessingService> logger)
{
    private const int MaxErrorMessageLength = 2_000;
    private const int MaxErrorDetailLength = 8_000;

    public async Task<ProcessingOutcome> HandleAsync(QueuedMessage message, CancellationToken ct)
    {
        if (message.Event is null)
        {
            await DeadLetterMalformedAsync(message, ct);
            return ProcessingOutcome.DeadLettered;
        }

        var webhookEvent = message.Event;
        var attempts = 0;
        var started = Stopwatch.GetTimestamp();

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["EventId"] = webhookEvent.EventId,
            ["Source"] = webhookEvent.Source,
            ["StreamId"] = message.StreamId
        });

        try
        {
            await pipeline.ExecuteAsync(async token =>
            {
                attempts++;
                if (attempts > 1)
                    metrics.RetryAttempted(webhookEvent.Source);

                await processor.ProcessAsync(webhookEvent, token);
            }, ct);

            await queue.AcknowledgeAsync(message.StreamId, ct);
            metrics.WebhookProcessed(webhookEvent.Source);
            metrics.ObserveProcessingDuration(webhookEvent.Source, "success", Stopwatch.GetElapsedTime(started));
            logger.LogInformation("Event processed after {Attempts} attempt(s)", attempts);
            return ProcessingOutcome.Succeeded;
        }
        catch (BrokenCircuitException ex)
        {
            logger.LogWarning("Circuit open; event deferred. RetryAfter={RetryAfter}", ex.RetryAfter);
            return ProcessingOutcome.Deferred;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // el mensaje queda pendiente (sin ACK) y se recupera tras el reinicio
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Event failed after {Attempts} attempt(s); moving to DLQ", attempts);

            await deadLetters.AddAsync(new DeadLetterEvent
            {
                Id = Guid.NewGuid(),
                EventId = webhookEvent.EventId,
                Source = webhookEvent.Source,
                IdempotencyKey = webhookEvent.IdempotencyKey,
                Payload = webhookEvent.Payload,
                ErrorMessage = Truncate(ex.Message, MaxErrorMessageLength),
                ErrorType = ex.GetType().FullName,
                ErrorDetail = Truncate(ex.ToString(), MaxErrorDetailLength),
                Attempts = attempts,
                ReceivedAt = webhookEvent.ReceivedAtUtc,
                FailedAt = clock.GetUtcNow().UtcDateTime,
                Status = DeadLetterStatus.Pending
            }, ct);

            // Primero DLQ y después ACK: si el ACK falla, el evento se reprocesa (at-least-once), nunca se pierde.
            await queue.AcknowledgeAsync(message.StreamId, ct);
            metrics.WebhookDeadLettered(webhookEvent.Source);
            metrics.ObserveProcessingDuration(webhookEvent.Source, "dead_letter", Stopwatch.GetElapsedTime(started));
            return ProcessingOutcome.DeadLettered;
        }
    }

    private async Task DeadLetterMalformedAsync(QueuedMessage message, CancellationToken ct)
    {
        logger.LogError("Malformed stream entry {StreamId}: {Reason}", message.StreamId, message.ParseError);

        var now = clock.GetUtcNow().UtcDateTime;
        await deadLetters.AddAsync(new DeadLetterEvent
        {
            Id = Guid.NewGuid(),
            EventId = Guid.NewGuid(),
            Source = "unknown",
            Payload = string.Empty,
            ErrorMessage = message.ParseError ?? "Malformed entry",
            ErrorType = "MalformedStreamEntry",
            Attempts = 0,
            ReceivedAt = now,
            FailedAt = now,
            Status = DeadLetterStatus.Pending
        }, ct);

        await queue.AcknowledgeAsync(message.StreamId, ct);
        metrics.WebhookDeadLettered("unknown");
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];
}
