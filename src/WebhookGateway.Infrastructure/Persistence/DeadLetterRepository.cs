using Dapper;
using Npgsql;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Models;

namespace WebhookGateway.Infrastructure.Persistence;

public sealed class DeadLetterRepository(NpgsqlDataSource dataSource) : IDeadLetterRepository
{
    private const string Columns =
        "Id, EventId, Source, IdempotencyKey, Payload, ErrorMessage, ErrorType, ErrorDetail, " +
        "Attempts, ReceivedAt, FailedAt, Status, RequeueCount, LastRequeuedAt";

    public async Task AddAsync(DeadLetterEvent deadLetter, CancellationToken ct)
    {
        const string sql = """
            INSERT INTO DeadLetterEvents
                (Id, EventId, Source, IdempotencyKey, Payload, ErrorMessage, ErrorType, ErrorDetail,
                 Attempts, ReceivedAt, FailedAt, Status, RequeueCount)
            VALUES
                (@Id, @EventId, @Source, @IdempotencyKey, @Payload, @ErrorMessage, @ErrorType, @ErrorDetail,
                 @Attempts, @ReceivedAt, @FailedAt, @Status, @RequeueCount)
            """;

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(sql, deadLetter, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<DeadLetterEvent>> ListAsync(string? status, int skip, int take, CancellationToken ct)
    {
        var where = status is null ? string.Empty : "WHERE Status = @Status";
        var sql = $"SELECT {Columns} FROM DeadLetterEvents {where} ORDER BY FailedAt DESC LIMIT @Take OFFSET @Skip";

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var rows = await connection.QueryAsync<DeadLetterEvent>(
            new CommandDefinition(sql, new { Status = status, Take = take, Skip = skip }, cancellationToken: ct));
        return rows.AsList();
    }

    public async Task<long> CountAsync(string? status, CancellationToken ct)
    {
        var where = status is null ? string.Empty : "WHERE Status = @Status";
        var sql = $"SELECT COUNT(*) FROM DeadLetterEvents {where}";

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        return await connection.ExecuteScalarAsync<long>(
            new CommandDefinition(sql, new { Status = status }, cancellationToken: ct));
    }

    public async Task<DeadLetterEvent?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var sql = $"SELECT {Columns} FROM DeadLetterEvents WHERE Id = @Id";

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        return await connection.QuerySingleOrDefaultAsync<DeadLetterEvent>(
            new CommandDefinition(sql, new { Id = id }, cancellationToken: ct));
    }

    public async Task<DeadLetterEvent?> TryClaimForRetryAsync(Guid id, CancellationToken ct)
    {
        // UPDATE ... RETURNING es atómico: dos reintentos simultáneos no pueden reencolar el mismo registro.
        var sql = $"""
            UPDATE DeadLetterEvents
               SET Status = 'Requeued', RequeueCount = RequeueCount + 1, LastRequeuedAt = now()
             WHERE Id = @Id AND Status = 'Pending'
            RETURNING {Columns}
            """;

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        return await connection.QuerySingleOrDefaultAsync<DeadLetterEvent>(
            new CommandDefinition(sql, new { Id = id }, cancellationToken: ct));
    }

    public async Task ReleaseRetryClaimAsync(Guid id, CancellationToken ct)
    {
        const string sql = """
            UPDATE DeadLetterEvents
               SET Status = 'Pending', RequeueCount = GREATEST(RequeueCount - 1, 0)
             WHERE Id = @Id AND Status = 'Requeued'
            """;

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: ct));
    }
}
