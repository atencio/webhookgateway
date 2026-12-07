using System.Text.Json;

namespace WebhookGateway.Api.Endpoints;

/// <summary>
/// Destino simulado de los webhooks (el Worker le reenvía cada evento). Sin estado ni almacenamiento:
/// solo espera y, según la probabilidad, responde 500. Parámetros por query o, si faltan,
/// por el objeto "mock" del cuerpo JSON: {"mock":{"failRate":0.3,"delayMs":200}}.
/// </summary>
public static class MockReceiverEndpoints
{
    public const int MaxDelayMs = 5_000; // menor que el timeout por intento (10 s)

    public static IEndpointRouteBuilder MapMockReceiverEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/mock-receiver", Handle).WithTags("Demo");
        return app;
    }

    public static async Task<IResult> Handle(HttpRequest request, double? failRate, int? delayMs, CancellationToken ct)
    {
        var fail = failRate;
        var delay = delayMs;

        if ((fail is null || delay is null) && request.ContentLength is > 0)
        {
            var (bodyFail, bodyDelay) = await ReadBodyHintsAsync(request, ct);
            fail ??= bodyFail;
            delay ??= bodyDelay;
        }

        var effectiveDelay = Math.Clamp(delay ?? 0, 0, MaxDelayMs);
        if (effectiveDelay > 0)
            await Task.Delay(effectiveDelay, ct);

        var rate = Math.Clamp(fail ?? 0d, 0d, 1d);
        if (rate > 0 && Random.Shared.NextDouble() < rate)
            return Results.Problem(statusCode: StatusCodes.Status500InternalServerError,
                title: "Mock receiver simulated failure.");

        return Results.Ok(new { received = true, delayMs = effectiveDelay, failRate = rate });
    }

    private static async Task<(double? FailRate, int? DelayMs)> ReadBodyHintsAsync(HttpRequest request, CancellationToken ct)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: ct);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("mock", out var mock) ||
                mock.ValueKind != JsonValueKind.Object)
                return (null, null);

            double? failRate = null;
            int? delayMs = null;
            if (mock.TryGetProperty("failRate", out var f) && f.TryGetDouble(out var failValue))
                failRate = failValue;
            if (mock.TryGetProperty("delayMs", out var d) && d.TryGetInt32(out var delayValue))
                delayMs = delayValue;
            return (failRate, delayMs);
        }
        catch (JsonException)
        {
            return (null, null); // cuerpo que no es JSON: se ignora
        }
    }
}
