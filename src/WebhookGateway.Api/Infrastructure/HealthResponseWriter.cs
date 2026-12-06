using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace WebhookGateway.Api.Infrastructure;

public static class HealthResponseWriter
{
    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        var payload = new
        {
            status = report.Status.ToString(),
            totalDurationMs = (long)report.TotalDuration.TotalMilliseconds,
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                durationMs = (long)e.Value.Duration.TotalMilliseconds,
                description = e.Value.Description // sin stack traces ni cadenas de conexión
            })
        };

        return context.Response.WriteAsJsonAsync(payload);
    }
}
