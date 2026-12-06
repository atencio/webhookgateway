using System.Text;
using Microsoft.Extensions.Options;
using WebhookGateway.Core.Options;
using WebhookGateway.Core.Services;

namespace WebhookGateway.Api.Endpoints;

public static class WebhookEndpoints
{
    public const string IdempotencyHeader = "X-Idempotency-Key";
    private const int MaxIdempotencyKeyLength = 255;

    public sealed record WebhookResponse(Guid EventId, string Status);

    public static IEndpointRouteBuilder MapWebhookEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/v1/webhooks")
            .WithTags("Webhooks")
            .MapPost("/{source}", IngestAsync);
        return app;
    }

    private static async Task<IResult> IngestAsync(
        string source,
        HttpRequest request,
        HttpResponse response,
        WebhookIngestionService ingestion,
        IOptions<IdempotencyOptions> idempotencyOptions,
        CancellationToken ct)
    {
        if (!SourceName.IsValid(source))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["source"] = ["Use 1-64 characters: letters, digits, '.', '_' or '-'."]
            });

        var key = request.Headers[IdempotencyHeader].ToString().Trim();
        if (key.Length is 0 or > MaxIdempotencyKeyLength)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [IdempotencyHeader] = [$"Header is required (max {MaxIdempotencyKeyLength} characters)."]
            });

        using var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
        var payload = await reader.ReadToEndAsync(ct);
        if (string.IsNullOrWhiteSpace(payload))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["body"] = ["The request body must not be empty."]
            });

        var result = await ingestion.IngestAsync(source, key, payload, ct);

        if (result.IsDuplicate)
        {
            response.Headers["Idempotent-Replayed"] = "true";
            return Results.Json(new WebhookResponse(result.EventId, "duplicate"),
                statusCode: idempotencyOptions.Value.DuplicateStatusCode);
        }

        return Results.Accepted(uri: null, new WebhookResponse(result.EventId, "accepted"));
    }
}
