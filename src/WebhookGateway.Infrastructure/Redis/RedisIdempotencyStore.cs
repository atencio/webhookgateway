using Microsoft.Extensions.Options;
using StackExchange.Redis;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Models;
using WebhookGateway.Core.Options;

namespace WebhookGateway.Infrastructure.Redis;

public sealed class RedisIdempotencyStore(
    IConnectionMultiplexer redis,
    IOptions<IdempotencyOptions> options) : IIdempotencyStore
{
    public async Task<IdempotencyReservation> TryReserveAsync(
        string source, string key, Guid eventId, CancellationToken ct)
    {
        var db = redis.GetDatabase();
        var redisKey = BuildKey(source, key);
        var ttl = options.Value.Ttl;

        // SET key value EX ttl NX: reserva atómica, sin carreras entre peticiones concurrentes.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var created = await db.StringSetAsync(redisKey, eventId.ToString("D"), ttl, false, When.NotExists)
                .WaitAsync(ct);
            if (created)
                return new IdempotencyReservation(true, eventId);

            var existing = await db.StringGetAsync(redisKey).WaitAsync(ct);
            if (existing.HasValue && Guid.TryParse(existing.ToString(), out var existingId))
                return new IdempotencyReservation(false, existingId);
            // La llave expiró entre el SET y el GET: se reintenta una vez.
        }

        throw new InvalidOperationException("Could not reserve or read the idempotency key.");
    }

    public async Task ReleaseAsync(string source, string key, CancellationToken ct) =>
        await redis.GetDatabase().KeyDeleteAsync(BuildKey(source, key)).WaitAsync(ct);

    private string BuildKey(string source, string key) => $"{options.Value.KeyPrefix}:{source}:{key}";
}
