using WebhookGateway.Core.Models;

namespace WebhookGateway.Core.Abstractions;

public interface IIdempotencyStore
{
    /// <summary>
    /// Reserva atómicamente la llave. Si ya existía devuelve IsNew=false y el EventId original.
    /// </summary>
    Task<IdempotencyReservation> TryReserveAsync(string source, string key, Guid eventId, CancellationToken ct);

    /// <summary>Libera la reserva (compensación cuando el encolado falla).</summary>
    Task ReleaseAsync(string source, string key, CancellationToken ct);
}
