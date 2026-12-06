namespace WebhookGateway.Core.Options;

public sealed class WebhookSecurityOptions
{
    public const string Section = "Webhook";

    /// <summary>Secreto HMAC por defecto (inyectar por variable de entorno Webhook__DefaultSecret).</summary>
    public string DefaultSecret { get; set; } = string.Empty;

    /// <summary>Secretos específicos por source (tienen prioridad sobre DefaultSecret).</summary>
    public Dictionary<string, string> SourceSecrets { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tamaño máximo del cuerpo aceptado. Protege la memoria del contenedor.</summary>
    public int MaxBodyBytes { get; set; } = 262_144;

    public string ResolveSecret(string source) =>
        SourceSecrets.TryGetValue(source, out var secret) && !string.IsNullOrEmpty(secret)
            ? secret
            : DefaultSecret;
}

public sealed class IdempotencyOptions
{
    public const string Section = "Idempotency";

    public TimeSpan Ttl { get; set; } = TimeSpan.FromHours(24);
    public string KeyPrefix { get; set; } = "idem";

    /// <summary>Código devuelto ante un duplicado: 200 (por defecto) o 409.</summary>
    public int DuplicateStatusCode { get; set; } = 200;
}

public sealed class EventStreamOptions
{
    public const string Section = "EventStream";

    public string StreamKey { get; set; } = "webhooks:events";
    public string ConsumerGroup { get; set; } = "webhook-workers";

    /// <summary>
    /// Backlog máximo (XLEN). Al superarlo la ingesta responde 503 en lugar de agotar la RAM de Redis.
    /// 0 desactiva el límite.
    /// </summary>
    public int MaxBacklog { get; set; } = 100_000;
}

public sealed class WorkerOptions
{
    public const string Section = "Worker";

    /// <summary>Nombre estable del consumer; en réplicas múltiples debe ser único por instancia.</summary>
    public string? ConsumerName { get; set; } = "worker-1";
    public int BatchSize { get; set; } = 10;
    public TimeSpan IdlePollDelay { get; set; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan ErrorBackoff { get; set; } = TimeSpan.FromSeconds(3);
    public TimeSpan ClaimInterval { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan ClaimMinIdle { get; set; } = TimeSpan.FromSeconds(60);
}

public sealed class ProcessingOptions
{
    public const string Section = "Processing";

    /// <summary>Probabilidad (0..1) de fallo simulado, para demostrar resiliencia.</summary>
    public double FailureProbability { get; set; } = 0.2;
    public TimeSpan SimulatedLatency { get; set; } = TimeSpan.FromMilliseconds(100);

    /// <summary>Si se define, el webhook se reenvía por HTTP POST a esta URL.</summary>
    public string? ForwardUrl { get; set; }

    public int MaxRetryAttempts { get; set; } = 3;
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(10);

    public double CircuitFailureRatio { get; set; } = 0.5;
    public int CircuitMinimumThroughput { get; set; } = 10;
    public TimeSpan CircuitSamplingDuration { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan CircuitBreakDuration { get; set; } = TimeSpan.FromSeconds(30);
}
