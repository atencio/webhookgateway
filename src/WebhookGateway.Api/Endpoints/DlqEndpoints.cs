using WebhookGateway.Core.Models;
using WebhookGateway.Core.Services;

namespace WebhookGateway.Api.Endpoints;

public static class DlqEndpoints
{
    public sealed record RetryResponse(Guid EventId, string StreamId, string Status);

    public static IEndpointRouteBuilder MapDlqEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/dlq").WithTags("Dead Letter Queue");
        group.MapGet("/", ListAsync);
        group.MapPost("/{id:guid}/retry", RetryAsync);
        return app;
    }

    private static async Task<IResult> ListAsync(
        DeadLetterService service, string? status, int? page, int? pageSize, CancellationToken ct)
    {
        if (status is not null && !DeadLetterStatus.IsValid(status))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["status"] = [$"Allowed values: {DeadLetterStatus.Pending}, {DeadLetterStatus.Requeued}."]
            });

        var result = await service.ListAsync(status, Math.Max(page ?? 1, 1), Math.Clamp(pageSize ?? 50, 1, 200), ct);
        return Results.Ok(result);
    }

    private static async Task<IResult> RetryAsync(Guid id, DeadLetterService service, CancellationToken ct)
    {
        var result = await service.RetryAsync(id, ct);

        return result.Status switch
        {
            DeadLetterRetryStatus.Requeued => Results.Accepted(
                uri: null, new RetryResponse(result.EventId!.Value, result.StreamId!, "requeued")),
            DeadLetterRetryStatus.NotFound => Results.Problem(
                statusCode: StatusCodes.Status404NotFound, title: "Dead letter event not found."),
            _ => Results.Problem(
                statusCode: StatusCodes.Status409Conflict, title: "The event was already requeued.")
        };
    }
}
