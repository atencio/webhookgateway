using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Models;
using WebhookGateway.Core.Services;

namespace WebhookGateway.UnitTests;

public class WebhookIngestionServiceTests
{
    private readonly IIdempotencyStore _store = Substitute.For<IIdempotencyStore>();
    private readonly IEventQueue _queue = Substitute.For<IEventQueue>();
    private readonly IGatewayMetrics _metrics = Substitute.For<IGatewayMetrics>();
    private readonly WebhookIngestionService _sut;

    public WebhookIngestionServiceTests()
    {
        _sut = new WebhookIngestionService(_store, _queue, _metrics, TimeProvider.System,
            NullLogger<WebhookIngestionService>.Instance);
    }

    [Fact]
    public async Task New_key_is_enqueued_and_accepted()
    {
        _store.TryReserveAsync("github", "key-1", Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => new IdempotencyReservation(true, call.ArgAt<Guid>(2)));

        var result = await _sut.IngestAsync("github", "key-1", "{\"a\":1}", CancellationToken.None);

        Assert.False(result.IsDuplicate);
        await _queue.Received(1).EnqueueAsync(
            Arg.Is<WebhookEvent>(e => e.EventId == result.EventId && e.Source == "github" &&
                                      e.Payload == "{\"a\":1}" && e.IdempotencyKey == "key-1"),
            Arg.Any<CancellationToken>());
        _metrics.Received(1).WebhookReceived("github");
    }

    [Fact]
    public async Task Duplicate_key_returns_original_event_without_enqueueing()
    {
        var originalId = Guid.NewGuid();
        _store.TryReserveAsync("github", "key-1", Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new IdempotencyReservation(false, originalId));

        var result = await _sut.IngestAsync("github", "key-1", "{}", CancellationToken.None);

        Assert.True(result.IsDuplicate);
        Assert.Equal(originalId, result.EventId);
        await _queue.DidNotReceiveWithAnyArgs().EnqueueAsync(default!, default);
        _metrics.Received(1).DuplicateDetected("github");
        _metrics.DidNotReceive().WebhookReceived(Arg.Any<string>());
    }

    [Fact]
    public async Task Enqueue_failure_releases_the_key_and_rethrows()
    {
        _store.TryReserveAsync("github", "key-1", Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => new IdempotencyReservation(true, call.ArgAt<Guid>(2)));
        _queue.EnqueueAsync(Arg.Any<WebhookEvent>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("redis down"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _sut.IngestAsync("github", "key-1", "{}", CancellationToken.None));

        await _store.Received(1).ReleaseAsync("github", "key-1", Arg.Any<CancellationToken>());
        _metrics.DidNotReceive().WebhookReceived(Arg.Any<string>());
    }

    [Theory]
    [InlineData("", "key")]
    [InlineData("github", " ")]
    public async Task Blank_arguments_are_rejected(string source, string key) =>
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            _sut.IngestAsync(source, key, "{}", CancellationToken.None));
}
