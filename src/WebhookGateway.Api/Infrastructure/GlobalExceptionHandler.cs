using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using StackExchange.Redis;
using WebhookGateway.Core.Abstractions;

namespace WebhookGateway.Api.Infrastructure;

/// <summary>Traduce excepciones no controladas a respuestas RFC 7807 (ProblemDetails).</summary>
public sealed class GlobalExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title) = exception switch
        {
            BadHttpRequestException bad => (bad.StatusCode, "The request is invalid."),
            OperationCanceledException when context.RequestAborted.IsCancellationRequested =>
                (499, "Client closed the request."),
            QueueFullException => (StatusCodes.Status503ServiceUnavailable, "The event queue is full. Retry later."),
            RedisException or NpgsqlException or TimeoutException =>
                (StatusCodes.Status503ServiceUnavailable, "A required dependency is temporarily unavailable."),
            _ => (StatusCodes.Status500InternalServerError, "An unexpected error occurred.")
        };

        if (status >= 500)
            logger.LogError(exception, "Unhandled exception. Path={Path} Status={Status}", context.Request.Path, status);
        else
            logger.LogWarning("Request failed. Path={Path} Status={Status} Reason={Reason}",
                context.Request.Path, status, exception.Message);

        if (exception is QueueFullException or RedisException or NpgsqlException)
            context.Response.Headers.RetryAfter = "30";

        context.Response.StatusCode = status;
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                Instance = context.Request.Path
            }
        });
    }
}
