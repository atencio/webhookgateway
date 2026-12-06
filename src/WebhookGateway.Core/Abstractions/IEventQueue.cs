using WebhookGateway.Core.Models;

namespace WebhookGateway.Core.Abstractions;

/// <summary>Cola de eventos con semántica de consumer groups (at-least-once).</summary>
public interface IEventQueue
{
    /// <summary>Crea el stream y el consumer group si no existen.</summary>
    Task EnsureReadyAsync(CancellationToken ct);

    /// <summary>Encola un evento. Lanza <see cref="QueueFullException"/> si se supera el backlog máximo.</summary>
    Task<string> EnqueueAsync(WebhookEvent webhookEvent, CancellationToken ct);

    /// <summary>Mensajes entregados a este consumer y todavía sin ACK (reintento tras caída).</summary>
    Task<IReadOnlyList<QueuedMessage>> ReadPendingAsync(string consumer, int count, CancellationToken ct);

    /// <summary>Mensajes nuevos nunca entregados al grupo.</summary>
    Task<IReadOnlyList<QueuedMessage>> ReadNewAsync(string consumer, int count, CancellationToken ct);

    /// <summary>Reclama mensajes abandonados por otros consumers (ej. contenedor anterior que murió).</summary>
    Task ClaimAbandonedAsync(string consumer, TimeSpan minIdle, int count, CancellationToken ct);

    /// <summary>Marca como procesado (XACK) y libera memoria (XDEL).</summary>
    Task AcknowledgeAsync(string streamId, CancellationToken ct);
}

public sealed class QueueFullException(long backlog) : Exception($"Event queue is full (backlog={backlog}).")
{
    public long Backlog { get; } = backlog;
}
