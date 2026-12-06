using System.Buffers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Options;
using WebhookGateway.Core.Services;

namespace WebhookGateway.Api.Middleware;

/// <summary>
/// Valida la firma HMAC-SHA256 (X-Hub-Signature-256) de POST /api/v1/webhooks/{source}
/// antes de tocar Redis. Lee el cuerpo una sola vez y lo deja disponible para el endpoint.
/// </summary>
public sealed class HmacSignatureMiddleware(
    RequestDelegate next,
    ISignatureValidator validator,
    IOptions<WebhookSecurityOptions> options,
    IGatewayMetrics metrics,
    ILogger<HmacSignatureMiddleware> logger)
{
    public const string SignatureHeader = "X-Hub-Signature-256";
    private static readonly PathString WebhookPrefix = new("/api/v1/webhooks");

    public async Task InvokeAsync(HttpContext context)
    {
        if (!HttpMethods.IsPost(context.Request.Method) ||
            !context.Request.Path.StartsWithSegments(WebhookPrefix, out var remaining))
        {
            await next(context);
            return;
        }

        var source = remaining.Value?.Trim('/') ?? string.Empty;
        if (!SourceName.IsValid(source))
        {
            await WriteProblemAsync(context, StatusCodes.Status400BadRequest, "Invalid webhook source.");
            return;
        }

        var settings = options.Value;

        if (context.Request.ContentLength > settings.MaxBodyBytes)
        {
            metrics.WebhookRejected("payload_too_large");
            await WriteProblemAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload too large.");
            return;
        }

        if (!context.Request.Headers.TryGetValue(SignatureHeader, out var signature) || StringValues.IsNullOrEmpty(signature))
        {
            metrics.WebhookRejected("missing_signature");
            await WriteProblemAsync(context, StatusCodes.Status401Unauthorized, $"Missing {SignatureHeader} header.");
            return;
        }

        var body = await ReadBodyAsync(context.Request, settings.MaxBodyBytes, context.RequestAborted);
        if (body is null)
        {
            metrics.WebhookRejected("payload_too_large");
            await WriteProblemAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload too large.");
            return;
        }

        if (!validator.IsValid(body, signature.ToString(), settings.ResolveSecret(source)))
        {
            metrics.WebhookRejected("invalid_signature");
            logger.LogWarning("Invalid webhook signature. Source={Source} RemoteIp={RemoteIp}",
                source, context.Connection.RemoteIpAddress);
            await WriteProblemAsync(context, StatusCodes.Status401Unauthorized, "Invalid signature.");
            return;
        }

        // El stream original ya fue consumido: se entrega una copia en memoria al endpoint.
        context.Request.Body = new MemoryStream(body, writable: false);
        await next(context);
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, int maxBytes, CancellationToken ct)
    {
        var capacity = (int)Math.Min(request.ContentLength ?? 4096, maxBytes);
        using var buffer = new MemoryStream(capacity);
        var chunk = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            int read;
            while ((read = await request.Body.ReadAsync(chunk.AsMemory(), ct)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                    return null;
                buffer.Write(chunk, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
        return buffer.ToArray();
    }

    private static Task WriteProblemAsync(HttpContext context, int status, string title)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(
            new ProblemDetails { Status = status, Title = title, Instance = context.Request.Path },
            options: null,
            contentType: "application/problem+json",
            cancellationToken: context.RequestAborted);
    }
}
