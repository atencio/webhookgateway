using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Polly;
using Polly.CircuitBreaker;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Models;
using WebhookGateway.Core.Options;
using WebhookGateway.Infrastructure.Processing;

namespace WebhookGateway.UnitTests;

public class EventProcessingServiceTests
{
    private static readonly WebhookEvent Event =
        new(Guid.NewGuid(), "github", "{\"a\":1}", "key-1", DateTime.UtcNow);

    private readonly IDeadLetterRepository _dlq = Substitute.For<IDeadLetterRepository>();
    private readonly IEventQueue _queue = Substitute.For<IEventQueue>();
    private readonly IGatewayMetrics _metrics = Substitute.For<IGatewayMetrics>();

    private EventProcessingService CreateSut(IWebhookProcessor processor, ResiliencePipeline? pipeline = null)
    {
        var options = new ProcessingOptions { RetryBaseDelay = TimeSpan.Zero, MaxRetryAttempts = 3 };
        return new EventProcessingService(processor, _dlq, _queue,
            pipeline ?? ResiliencePipelineFactory.Create(options, NullLogger.Instance),
            _metrics, TimeProvider.System, NullLogger<EventProcessingService>.Instance);
    }

    [Fact]
    public async Task Success_acknowledges_and_records_metrics()
    {
        var processor = new FlakyProcessor(failuresBeforeSuccess: 0);

        var outcome = await CreateSut(processor).HandleAsync(new QueuedMessage("1-0", Event), CancellationToken.None);

        Assert.Equal(ProcessingOutcome.Succeeded, outcome);
        Assert.Equal(1, processor.Calls);
        await _queue.Received(1).AcknowledgeAsync("1-0", Arg.Any<CancellationToken>());
        _metrics.Received(1).WebhookProcessed("github");
        _metrics.DidNotReceive().RetryAttempted(Arg.Any<string>());
        await _dlq.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task Transient_failures_are_retried_until_success()
    {
        var processor = new FlakyProcessor(failuresBeforeSuccess: 2);

        var outcome = await CreateSut(processor).HandleAsync(new QueuedMessage("1-0", Event), CancellationToken.None);

        Assert.Equal(ProcessingOutcome.Succeeded, outcome);
        Assert.Equal(3, processor.Calls);
        _metrics.Received(2).RetryAttempted("github");
        await _queue.Received(1).AcknowledgeAsync("1-0", Arg.Any<CancellationToken>());
        await _dlq.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task Exhausted_retries_move_event_to_dlq_and_acknowledge()
    {
        var processor = new FlakyProcessor(failuresBeforeSuccess: int.MaxValue);

        var outcome = await CreateSut(processor).HandleAsync(new QueuedMessage("1-0", Event), CancellationToken.None);

        Assert.Equal(ProcessingOutcome.DeadLettered, outcome);
        Assert.Equal(4, processor.Calls); // 1 intento + 3 reintentos
        await _dlq.Received(1).AddAsync(
            Arg.Is<DeadLetterEvent>(d => d.EventId == Event.EventId && d.Attempts == 4 &&
                                         d.Source == "github" && d.Status == DeadLetterStatus.Pending &&
                                         d.ErrorMessage.Contains("boom")),
            Arg.Any<CancellationToken>());
        await _queue.Received(1).AcknowledgeAsync("1-0", Arg.Any<CancellationToken>());
        _metrics.Received(1).WebhookDeadLettered("github");
        _metrics.DidNotReceive().WebhookProcessed(Arg.Any<string>());
    }

    [Fact]
    public async Task Open_circuit_defers_without_dlq_or_ack()
    {
        var processor = Substitute.For<IWebhookProcessor>();
        processor.ProcessAsync(Arg.Any<WebhookEvent>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new BrokenCircuitException());

        var outcome = await CreateSut(processor, ResiliencePipeline.Empty)
            .HandleAsync(new QueuedMessage("1-0", Event), CancellationToken.None);

        Assert.Equal(ProcessingOutcome.Deferred, outcome);
        await _queue.DidNotReceiveWithAnyArgs().AcknowledgeAsync(default!, default);
        await _dlq.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task Malformed_entry_goes_to_dlq_and_is_acknowledged()
    {
        var processor = new FlakyProcessor(0);

        var outcome = await CreateSut(processor)
            .HandleAsync(new QueuedMessage("9-0", null, "bad fields"), CancellationToken.None);

        Assert.Equal(ProcessingOutcome.DeadLettered, outcome);
        Assert.Equal(0, processor.Calls);
        await _dlq.Received(1).AddAsync(
            Arg.Is<DeadLetterEvent>(d => d.ErrorType == "MalformedStreamEntry" && d.ErrorMessage == "bad fields"),
            Arg.Any<CancellationToken>());
        await _queue.Received(1).AcknowledgeAsync("9-0", Arg.Any<CancellationToken>());
    }

    private sealed class FlakyProcessor(int failuresBeforeSuccess) : IWebhookProcessor
    {
        public int Calls { get; private set; }

        public Task ProcessAsync(WebhookEvent webhookEvent, CancellationToken ct)
        {
            Calls++;
            return Calls <= failuresBeforeSuccess
                ? throw new SimulatedProcessingException("boom")
                : Task.CompletedTask;
        }
    }
}
