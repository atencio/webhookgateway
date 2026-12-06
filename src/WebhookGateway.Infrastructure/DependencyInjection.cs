using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Polly;
using StackExchange.Redis;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Options;
using WebhookGateway.Core.Services;
using WebhookGateway.Infrastructure.Health;
using WebhookGateway.Infrastructure.Observability;
using WebhookGateway.Infrastructure.Persistence;
using WebhookGateway.Infrastructure.Processing;
using WebhookGateway.Infrastructure.Redis;

namespace WebhookGateway.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddGatewayInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        AddOptions(services, configuration);

        var postgres = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");
        var redisConnection = configuration.GetConnectionString("Redis")
            ?? throw new InvalidOperationException("ConnectionStrings:Redis is not configured.");

        // Un único multiplexer y un único data source (con pool) para todo el proceso.
        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var redisOptions = ConfigurationOptions.Parse(redisConnection);
            redisOptions.AbortOnConnectFail = false; // la API arranca aunque Redis tarde; /health lo reflejará
            redisOptions.ClientName = "webhook-gateway";
            return ConnectionMultiplexer.Connect(redisOptions);
        });
        services.AddSingleton(_ => new NpgsqlDataSourceBuilder(postgres).Build());

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISignatureValidator, HmacSha256SignatureValidator>();
        services.AddSingleton<IIdempotencyStore, RedisIdempotencyStore>();
        services.AddSingleton<IEventQueue, RedisStreamEventQueue>();
        services.AddSingleton<IDeadLetterRepository, DeadLetterRepository>();
        services.AddSingleton<IGatewayMetrics, PrometheusGatewayMetrics>();

        services.AddHttpClient(SimulatedWebhookProcessor.HttpClientName,
            client => client.Timeout = Timeout.InfiniteTimeSpan); // el timeout lo gobierna Polly
        services.AddSingleton<IWebhookProcessor, SimulatedWebhookProcessor>();

        services.AddSingleton(sp => ResiliencePipelineFactory.Create(
            sp.GetRequiredService<IOptions<ProcessingOptions>>().Value,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("WebhookGateway.Resilience")));

        services.AddSingleton<WebhookIngestionService>();
        services.AddSingleton<DeadLetterService>();
        services.AddSingleton<EventProcessingService>();
        services.AddHostedService<StreamConsumerWorker>();

        services.AddHealthChecks()
            .AddCheck<PostgresHealthCheck>("postgres", HealthStatus.Unhealthy, ["ready"], TimeSpan.FromSeconds(3))
            .AddCheck<RedisHealthCheck>("redis", HealthStatus.Unhealthy, ["ready"], TimeSpan.FromSeconds(3));

        return services;
    }

    private static void AddOptions(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<WebhookSecurityOptions>()
            .Bind(configuration.GetSection(WebhookSecurityOptions.Section))
            .Validate(o => !string.IsNullOrWhiteSpace(o.DefaultSecret) || o.SourceSecrets.Count > 0,
                "Webhook:DefaultSecret or Webhook:SourceSecrets must be configured.")
            .Validate(o => o.MaxBodyBytes is > 0 and <= 10_485_760, "Webhook:MaxBodyBytes must be between 1 and 10 MB.")
            .ValidateOnStart();

        services.AddOptions<IdempotencyOptions>()
            .Bind(configuration.GetSection(IdempotencyOptions.Section))
            .Validate(o => o.Ttl > TimeSpan.Zero, "Idempotency:Ttl must be positive.")
            .Validate(o => o.DuplicateStatusCode is 200 or 409, "Idempotency:DuplicateStatusCode must be 200 or 409.")
            .ValidateOnStart();

        services.AddOptions<EventStreamOptions>()
            .Bind(configuration.GetSection(EventStreamOptions.Section))
            .Validate(o => !string.IsNullOrWhiteSpace(o.StreamKey) && !string.IsNullOrWhiteSpace(o.ConsumerGroup),
                "EventStream:StreamKey and ConsumerGroup are required.")
            .ValidateOnStart();

        services.AddOptions<WorkerOptions>()
            .Bind(configuration.GetSection(WorkerOptions.Section))
            .Validate(o => o.BatchSize is > 0 and <= 500, "Worker:BatchSize must be between 1 and 500.")
            .ValidateOnStart();

        services.AddOptions<ProcessingOptions>()
            .Bind(configuration.GetSection(ProcessingOptions.Section))
            .Validate(o => o.FailureProbability is >= 0 and <= 1, "Processing:FailureProbability must be between 0 and 1.")
            .Validate(o => o.MaxRetryAttempts is >= 0 and <= 10, "Processing:MaxRetryAttempts must be between 0 and 10.")
            .ValidateOnStart();
    }
}
