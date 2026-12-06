namespace WebhookGateway.Core.Models;

public static class DeadLetterStatus
{
    public const string Pending = "Pending";
    public const string Requeued = "Requeued";

    public static bool IsValid(string? value) =>
        value is Pending or Requeued;
}

/// <summary>Fila de la tabla DeadLetterEvents. Propiedades init-only para hidratación con Dapper.</summary>
public sealed class DeadLetterEvent
{
    public Guid Id { get; init; }
    public Guid EventId { get; init; }
    public string Source { get; init; } = string.Empty;
    public string? IdempotencyKey { get; init; }
    public string Payload { get; init; } = string.Empty;
    public string ErrorMessage { get; init; } = string.Empty;
    public string? ErrorType { get; init; }
    public string? ErrorDetail { get; init; }
    public int Attempts { get; init; }
    public DateTime ReceivedAt { get; init; }
    public DateTime FailedAt { get; init; }
    public string Status { get; init; } = DeadLetterStatus.Pending;
    public int RequeueCount { get; init; }
    public DateTime? LastRequeuedAt { get; init; }
}

public sealed record DeadLetterPage(int Page, int PageSize, long Total, IReadOnlyList<DeadLetterEvent> Items);

public enum DeadLetterRetryStatus { Requeued, NotFound, NotPending }

public readonly record struct DeadLetterRetryResult(
    DeadLetterRetryStatus Status,
    Guid? EventId = null,
    string? StreamId = null);
