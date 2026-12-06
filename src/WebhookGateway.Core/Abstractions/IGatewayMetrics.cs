namespace WebhookGateway.Core.Abstractions;

public interface IGatewayMetrics
{
    void WebhookReceived(string source);
    void DuplicateDetected(string source);
    void WebhookRejected(string reason);
    void WebhookProcessed(string source);
    void WebhookDeadLettered(string source);
    void RetryAttempted(string source);
    void ObserveProcessingDuration(string source, string outcome, TimeSpan duration);
}
