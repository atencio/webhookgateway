using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Models;
using WebhookGateway.Core.Options;

namespace WebhookGateway.Infrastructure.Processing;

/// <summary>
/// Consume Redis Streams con consumer groups. Orden de lectura en cada ciclo:
/// 1) reclamar mensajes abandonados (periódico), 2) pendientes propios, 3) mensajes nuevos.
/// </summary>
public sealed class StreamConsumerWorker(
    IEventQueue queue,
    EventProcessingService processing,
    IOptions<WorkerOptions> options,
    TimeProvider clock,
    ILogger<StreamConsumerWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = options.Value;
        var consumer = string.IsNullOrWhiteSpace(opts.ConsumerName) ? Environment.MachineName : opts.ConsumerName!;
        logger.LogInformation("Stream consumer starting. Consumer={Consumer} BatchSize={BatchSize}", consumer, opts.BatchSize);

        if (!await EnsureQueueReadyAsync(stoppingToken))
            return;

        var nextClaimAt = clock.GetUtcNow();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (clock.GetUtcNow() >= nextClaimAt)
                {
                    await queue.ClaimAbandonedAsync(consumer, opts.ClaimMinIdle, opts.BatchSize, stoppingToken);
                    nextClaimAt = clock.GetUtcNow() + opts.ClaimInterval;
                }

                var batch = await queue.ReadPendingAsync(consumer, opts.BatchSize, stoppingToken);
                if (batch.Count == 0)
                    batch = await queue.ReadNewAsync(consumer, opts.BatchSize, stoppingToken);

                if (batch.Count == 0)
                {
                    await DelayAsync(opts.IdlePollDelay, stoppingToken);
                    continue;
                }

                await ProcessBatchAsync(batch, opts, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Consumer loop error; backing off {Backoff}", opts.ErrorBackoff);
                await DelayAsync(opts.ErrorBackoff, stoppingToken);
            }
        }

        logger.LogInformation("Stream consumer stopped gracefully.");
    }

    private async Task ProcessBatchAsync(IReadOnlyList<QueuedMessage> batch, WorkerOptions opts, CancellationToken stoppingToken)
    {
        foreach (var message in batch)
        {
            // Graceful shutdown: el mensaje en curso se completa con CancellationToken.None.
            // Su duración está acotada por el timeout por intento y los reintentos de Polly.
            // Los mensajes restantes del lote quedan pendientes (sin ACK) y se retoman al reiniciar.
            var outcome = await processing.HandleAsync(message, CancellationToken.None);

            if (outcome == ProcessingOutcome.Deferred)
            {
                await DelayAsync(opts.ErrorBackoff, stoppingToken);
                return; // el mensaje diferido sigue en el PEL y se relee en el siguiente ciclo
            }

            if (stoppingToken.IsCancellationRequested)
                return;
        }
    }

    private async Task<bool> EnsureQueueReadyAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await queue.EnsureReadyAsync(ct);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Redis not ready; retrying in 5s");
                await DelayAsync(TimeSpan.FromSeconds(5), ct);
            }
        }
        return false;
    }

    private static async Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException)
        {
            // apagado en curso: el bucle principal lo detecta
        }
    }
}
