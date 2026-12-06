using WebhookGateway.Core.Models;

namespace WebhookGateway.Core.Abstractions;

public interface IDeadLetterRepository
{
    Task AddAsync(DeadLetterEvent deadLetter, CancellationToken ct);
    Task<IReadOnlyList<DeadLetterEvent>> ListAsync(string? status, int skip, int take, CancellationToken ct);
    Task<long> CountAsync(string? status, CancellationToken ct);
    Task<DeadLetterEvent?> GetByIdAsync(Guid id, CancellationToken ct);

    /// <summary>Pasa Pending → Requeued de forma atómica. Null si no existe o no estaba Pending.</summary>
    Task<DeadLetterEvent?> TryClaimForRetryAsync(Guid id, CancellationToken ct);

    /// <summary>Revierte el claim si el reencolado falló.</summary>
    Task ReleaseRetryClaimAsync(Guid id, CancellationToken ct);
}
