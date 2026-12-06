using NSubstitute;
using NSubstitute.ExceptionExtensions;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Models;
using WebhookGateway.Core.Services;

namespace WebhookGateway.UnitTests;

public class DeadLetterServiceTests
{
    private readonly IDeadLetterRepository _repository = Substitute.For<IDeadLetterRepository>();
    private readonly IEventQueue _queue = Substitute.For<IEventQueue>();
    private readonly DeadLetterService _sut;

    public DeadLetterServiceTests() => _sut = new DeadLetterService(_repository, _queue);

    private static DeadLetterEvent Row(Guid id) => new()
    {
        Id = id, EventId = Guid.NewGuid(), Source = "github", Payload = "{}", IdempotencyKey = "k",
        ReceivedAt = DateTime.UtcNow, Status = DeadLetterStatus.Requeued
    };

    [Fact]
    public async Task Retry_requeues_the_original_event()
    {
        var id = Guid.NewGuid();
        var row = Row(id);
        _repository.TryClaimForRetryAsync(id, Arg.Any<CancellationToken>()).Returns(row);
        _queue.EnqueueAsync(Arg.Any<WebhookEvent>(), Arg.Any<CancellationToken>()).Returns("55-0");

        var result = await _sut.RetryAsync(id, CancellationToken.None);

        Assert.Equal(DeadLetterRetryStatus.Requeued, result.Status);
        Assert.Equal(row.EventId, result.EventId);
        Assert.Equal("55-0", result.StreamId);
        await _queue.Received(1).EnqueueAsync(
            Arg.Is<WebhookEvent>(e => e.EventId == row.EventId && e.Payload == "{}"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Retry_of_unknown_id_returns_not_found()
    {
        _repository.TryClaimForRetryAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((DeadLetterEvent?)null);
        _repository.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((DeadLetterEvent?)null);

        var result = await _sut.RetryAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(DeadLetterRetryStatus.NotFound, result.Status);
        await _queue.DidNotReceiveWithAnyArgs().EnqueueAsync(default!, default);
    }

    [Fact]
    public async Task Retry_of_already_requeued_event_returns_not_pending()
    {
        var id = Guid.NewGuid();
        _repository.TryClaimForRetryAsync(id, Arg.Any<CancellationToken>()).Returns((DeadLetterEvent?)null);
        _repository.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(Row(id));

        var result = await _sut.RetryAsync(id, CancellationToken.None);

        Assert.Equal(DeadLetterRetryStatus.NotPending, result.Status);
    }

    [Fact]
    public async Task Enqueue_failure_releases_the_claim()
    {
        var id = Guid.NewGuid();
        _repository.TryClaimForRetryAsync(id, Arg.Any<CancellationToken>()).Returns(Row(id));
        _queue.EnqueueAsync(Arg.Any<WebhookEvent>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new QueueFullException(100));

        await Assert.ThrowsAsync<QueueFullException>(() => _sut.RetryAsync(id, CancellationToken.None));

        await _repository.Received(1).ReleaseRetryClaimAsync(id, Arg.Any<CancellationToken>());
    }
}
