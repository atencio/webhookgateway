using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Models;

namespace WebhookGateway.Core.Services;

public sealed class DeadLetterService(IDeadLetterRepository repository, IEventQueue queue)
{
    public async Task<DeadLetterPage> ListAsync(string? status, int page, int pageSize, CancellationToken ct)
    {
        var skip = (page - 1) * pageSize;
        var items = await repository.ListAsync(status, skip, pageSize, ct);
        var total = await repository.CountAsync(status, ct);
        return new DeadLetterPage(page, pageSize, total, items);
    }

    public async Task<DeadLetterRetryResult> RetryAsync(Guid id, CancellationToken ct)
    {
        var claimed = await repository.TryClaimForRetryAsync(id, ct);
        if (claimed is null)
        {
            var existing = await repository.GetByIdAsync(id, ct);
            return new DeadLetterRetryResult(existing is null
                ? DeadLetterRetryStatus.NotFound
                : DeadLetterRetryStatus.NotPending);
        }

        var webhookEvent = new WebhookEvent(
            claimed.EventId,
            claimed.Source,
            claimed.Payload,
            claimed.IdempotencyKey ?? string.Empty,
            claimed.ReceivedAt);

        try
        {
            var streamId = await queue.EnqueueAsync(webhookEvent, ct);
            return new DeadLetterRetryResult(DeadLetterRetryStatus.Requeued, claimed.EventId, streamId);
        }
        catch
        {
            await repository.ReleaseRetryClaimAsync(id, CancellationToken.None);
            throw;
        }
    }
}
