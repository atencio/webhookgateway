using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;
using WebhookGateway.Core.Options;

namespace WebhookGateway.Infrastructure.Processing;

public static class ResiliencePipelineFactory
{
    /// <summary>
    /// Orden (de fuera hacia dentro): Retry → CircuitBreaker → Timeout.
    /// El circuit breaker es único para el pipeline; si hubiera varios destinos, crear un pipeline por destino.
    /// </summary>
    public static ResiliencePipeline Create(ProcessingOptions options, ILogger logger)
    {
        return new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = options.MaxRetryAttempts,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = options.RetryBaseDelay,
                // Con el circuito abierto no se reintenta: el mensaje se difiere (ver EventProcessingService).
                ShouldHandle = new PredicateBuilder().Handle<Exception>(
                    ex => ex is not OperationCanceledException and not BrokenCircuitException),
                OnRetry = args =>
                {
                    logger.LogWarning(args.Outcome.Exception,
                        "Processing attempt {Attempt} failed; retrying in {Delay}",
                        args.AttemptNumber + 1, args.RetryDelay);
                    return default;
                }
            })
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                FailureRatio = options.CircuitFailureRatio,
                MinimumThroughput = options.CircuitMinimumThroughput,
                SamplingDuration = options.CircuitSamplingDuration,
                BreakDuration = options.CircuitBreakDuration,
                ShouldHandle = new PredicateBuilder().Handle<Exception>(ex => ex is not OperationCanceledException),
                OnOpened = args =>
                {
                    logger.LogError("Circuit breaker OPENED for {BreakDuration}", args.BreakDuration);
                    return default;
                },
                OnClosed = _ =>
                {
                    logger.LogInformation("Circuit breaker CLOSED");
                    return default;
                }
            })
            .AddTimeout(new TimeoutStrategyOptions { Timeout = options.AttemptTimeout })
            .Build();
    }
}
