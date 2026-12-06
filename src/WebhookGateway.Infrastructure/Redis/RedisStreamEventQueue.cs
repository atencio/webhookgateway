using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Models;
using WebhookGateway.Core.Options;

namespace WebhookGateway.Infrastructure.Redis;

public sealed class RedisStreamEventQueue(
    IConnectionMultiplexer redis,
    IOptions<EventStreamOptions> options,
    ILogger<RedisStreamEventQueue> logger) : IEventQueue
{
    private static class Field
    {
        public const string EventId = "eventId";
        public const string Source = "source";
        public const string Payload = "payload";
        public const string IdempotencyKey = "idempotencyKey";
        public const string ReceivedAt = "receivedAt";
    }

    private EventStreamOptions Opts => options.Value;
    private IDatabase Db => redis.GetDatabase();

    public async Task EnsureReadyAsync(CancellationToken ct)
    {
        try
        {
            await Db.StreamCreateConsumerGroupAsync(Opts.StreamKey, Opts.ConsumerGroup, StreamPosition.Beginning, createStream: true)
                .WaitAsync(ct);
            logger.LogInformation("Consumer group created. Stream={Stream} Group={Group}", Opts.StreamKey, Opts.ConsumerGroup);
        }
        catch (RedisServerException ex) when (ex.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal))
        {
            // El grupo ya existe: situación normal en reinicios.
        }
    }

    public async Task<string> EnqueueAsync(WebhookEvent webhookEvent, CancellationToken ct)
    {
        var db = Db;

        // Backpressure: XLEN es O(1) y evita que un pico agote los 1 GB de la instancia.
        if (Opts.MaxBacklog > 0)
        {
            var length = await db.StreamLengthAsync(Opts.StreamKey).WaitAsync(ct);
            if (length >= Opts.MaxBacklog)
                throw new QueueFullException(length);
        }

        var entries = new[]
        {
            new NameValueEntry(Field.EventId, webhookEvent.EventId.ToString("D")),
            new NameValueEntry(Field.Source, webhookEvent.Source),
            new NameValueEntry(Field.Payload, webhookEvent.Payload),
            new NameValueEntry(Field.IdempotencyKey, webhookEvent.IdempotencyKey),
            new NameValueEntry(Field.ReceivedAt, webhookEvent.ReceivedAtUtc.ToString("O", CultureInfo.InvariantCulture)),
        };

        // Sin MAXLEN: recortar descartaría mensajes aún no procesados. Los ACK hacen XDEL.
        var id = await db.StreamAddAsync(Opts.StreamKey, entries).WaitAsync(ct);
        return id.ToString();
    }

    public Task<IReadOnlyList<QueuedMessage>> ReadPendingAsync(string consumer, int count, CancellationToken ct) =>
        ReadAsync(consumer, StreamPosition.Beginning, count, ct);

    public Task<IReadOnlyList<QueuedMessage>> ReadNewAsync(string consumer, int count, CancellationToken ct) =>
        ReadAsync(consumer, StreamPosition.NewMessages, count, ct);

    public async Task ClaimAbandonedAsync(string consumer, TimeSpan minIdle, int count, CancellationToken ct)
    {
        var result = await Db.StreamAutoClaimAsync(
                Opts.StreamKey, Opts.ConsumerGroup, consumer, (long)minIdle.TotalMilliseconds, StreamPosition.Beginning, count)
            .WaitAsync(ct);

        if (result.ClaimedEntries.Length > 0)
            logger.LogWarning("Claimed {Count} abandoned messages for consumer {Consumer}", result.ClaimedEntries.Length, consumer);
    }

    public async Task AcknowledgeAsync(string streamId, CancellationToken ct)
    {
        var db = Db;
        await db.StreamAcknowledgeAsync(Opts.StreamKey, Opts.ConsumerGroup, streamId).WaitAsync(ct);
        await db.StreamDeleteAsync(Opts.StreamKey, new RedisValue[] { streamId }).WaitAsync(ct);
    }

    private async Task<IReadOnlyList<QueuedMessage>> ReadAsync(
        string consumer, RedisValue position, int count, CancellationToken ct)
    {
        var entries = await Db.StreamReadGroupAsync(Opts.StreamKey, Opts.ConsumerGroup, consumer, position, count)
            .WaitAsync(ct);

        if (entries.Length == 0)
            return Array.Empty<QueuedMessage>();

        var messages = new List<QueuedMessage>(entries.Length);
        foreach (var entry in entries)
        {
            if (!entry.IsNull)
                messages.Add(Parse(entry));
        }
        return messages;
    }

    private static QueuedMessage Parse(StreamEntry entry)
    {
        var streamId = entry.Id.ToString();

        string? Get(string name)
        {
            foreach (var value in entry.Values)
            {
                if (value.Name == name)
                    return value.Value.ToString();
            }
            return null;
        }

        var eventId = Get(Field.EventId);
        var source = Get(Field.Source);
        var payload = Get(Field.Payload);
        var receivedAt = Get(Field.ReceivedAt);

        if (!Guid.TryParse(eventId, out var parsedId) || source is null || payload is null)
            return new QueuedMessage(streamId, null, "Entry has missing or invalid fields (it may have been deleted).");

        var received = DateTime.TryParse(receivedAt, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind | DateTimeStyles.AdjustToUniversal, out var parsedDate)
            ? parsedDate
            : DateTime.UtcNow;

        return new QueuedMessage(streamId,
            new WebhookEvent(parsedId, source, payload, Get(Field.IdempotencyKey) ?? string.Empty, received));
    }
}
