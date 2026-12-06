using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Models;
using WebhookGateway.Core.Options;

namespace WebhookGateway.Infrastructure.Processing;

public sealed class SimulatedProcessingException(string message) : Exception(message);

/// <summary>
/// Reenvía el webhook a ForwardUrl (si está configurada) o simula trabajo con latencia.
/// En ambos casos inyecta fallos con probabilidad configurable (chaos) para demostrar resiliencia.
/// </summary>
public sealed class SimulatedWebhookProcessor(
    IHttpClientFactory httpClientFactory,
    IOptions<ProcessingOptions> options) : IWebhookProcessor
{
    public const string HttpClientName = "webhook-forwarder";

    public async Task ProcessAsync(WebhookEvent webhookEvent, CancellationToken ct)
    {
        var opts = options.Value;

        if (opts.FailureProbability > 0 && Random.Shared.NextDouble() < opts.FailureProbability)
        {
            // Se simula la latencia antes de fallar para que el comportamiento sea realista.
            if (opts.SimulatedLatency > TimeSpan.Zero)
                await Task.Delay(opts.SimulatedLatency, ct);

            throw new SimulatedProcessingException(
                $"Simulated failure while processing event {webhookEvent.EventId} (p={opts.FailureProbability:P0}).");
        }

        if (string.IsNullOrWhiteSpace(opts.ForwardUrl))
        {
            if (opts.SimulatedLatency > TimeSpan.Zero)
                await Task.Delay(opts.SimulatedLatency, ct);
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, opts.ForwardUrl)
        {
            Content = new StringContent(webhookEvent.Payload, Encoding.UTF8, new MediaTypeHeaderValue("application/json"))
        };
        request.Headers.Add("X-Event-Id", webhookEvent.EventId.ToString("D"));
        request.Headers.Add("X-Webhook-Source", webhookEvent.Source);
        if (!string.IsNullOrEmpty(webhookEvent.IdempotencyKey))
            request.Headers.Add("X-Idempotency-Key", webhookEvent.IdempotencyKey);

        var client = httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
    }
}
