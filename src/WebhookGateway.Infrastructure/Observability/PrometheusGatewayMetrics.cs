using Microsoft.Extensions.Options;
using Prometheus;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Options;

namespace WebhookGateway.Infrastructure.Observability;

/// <summary>
/// Métricas expuestas en /metrics. El label "source" solo toma valores de las fuentes configuradas
/// (Webhook:SourceSecrets); cualquier otra se agrupa en "other" para evitar explosión de cardinalidad.
/// </summary>
public sealed class PrometheusGatewayMetrics : IGatewayMetrics
{
    private static readonly string[] SourceLabel = ["source"];

    private static readonly Counter Received = Metrics.CreateCounter(
        "webhook_gateway_received_total", "Webhooks accepted and enqueued.",
        new CounterConfiguration { LabelNames = SourceLabel });

    private static readonly Counter Duplicates = Metrics.CreateCounter(
        "webhook_gateway_duplicates_total", "Webhooks ignored by idempotency.",
        new CounterConfiguration { LabelNames = SourceLabel });

    private static readonly Counter Rejected = Metrics.CreateCounter(
        "webhook_gateway_rejected_total", "Webhooks rejected before processing.",
        new CounterConfiguration { LabelNames = ["reason"] });

    private static readonly Counter Processed = Metrics.CreateCounter(
        "webhook_gateway_processed_total", "Webhooks processed successfully.",
        new CounterConfiguration { LabelNames = SourceLabel });

    private static readonly Counter DeadLettered = Metrics.CreateCounter(
        "webhook_gateway_dead_lettered_total", "Webhooks moved to the dead letter queue.",
        new CounterConfiguration { LabelNames = SourceLabel });

    private static readonly Counter Retries = Metrics.CreateCounter(
        "webhook_gateway_retries_total", "Processing retries performed.",
        new CounterConfiguration { LabelNames = SourceLabel });

    private static readonly Histogram ProcessingDuration = Metrics.CreateHistogram(
        "webhook_gateway_processing_duration_seconds", "Total processing time per event, including retries.",
        new HistogramConfiguration
        {
            LabelNames = ["source", "outcome"],
            Buckets = Histogram.ExponentialBuckets(0.01, 2, 12) // 10 ms .. ~20 s
        });

    private readonly HashSet<string> _knownSources;

    public PrometheusGatewayMetrics(IOptions<WebhookSecurityOptions> options)
    {
        _knownSources = new HashSet<string>(options.Value.SourceSecrets.Keys, StringComparer.OrdinalIgnoreCase);
    }

    public void WebhookReceived(string source) => Received.WithLabels(Label(source)).Inc();
    public void DuplicateDetected(string source) => Duplicates.WithLabels(Label(source)).Inc();
    public void WebhookRejected(string reason) => Rejected.WithLabels(reason).Inc();
    public void WebhookProcessed(string source) => Processed.WithLabels(Label(source)).Inc();
    public void WebhookDeadLettered(string source) => DeadLettered.WithLabels(Label(source)).Inc();
    public void RetryAttempted(string source) => Retries.WithLabels(Label(source)).Inc();

    public void ObserveProcessingDuration(string source, string outcome, TimeSpan duration) =>
        ProcessingDuration.WithLabels(Label(source), outcome).Observe(duration.TotalSeconds);

    private string Label(string source) => _knownSources.Contains(source) ? source : "other";
}
