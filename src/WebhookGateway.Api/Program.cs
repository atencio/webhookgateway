using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.OpenApi.Models;
using Prometheus;
using Serilog;
using Serilog.Formatting.Compact;
using WebhookGateway.Api.Endpoints;
using WebhookGateway.Api.Infrastructure;
using WebhookGateway.Api.Middleware;
using WebhookGateway.Core.Options;
using WebhookGateway.Infrastructure;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console(new RenderedCompactJsonFormatter())
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog((context, services, logger) => logger
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .Enrich.WithProperty("Service", "webhook-gateway")
        .WriteTo.Console(new RenderedCompactJsonFormatter())); // logs JSON estructurados (una línea por evento)

    var webhookOptions = builder.Configuration.GetSection(WebhookSecurityOptions.Section).Get<WebhookSecurityOptions>()
                         ?? new WebhookSecurityOptions();

    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        kestrel.AddServerHeader = false;
        kestrel.Limits.MaxRequestBodySize = webhookOptions.MaxBodyBytes;
    });

    // Tiempo de gracia del host para que el worker termine el mensaje en curso.
    // En Docker Compose usar stop_grace_period >= este valor.
    builder.Services.Configure<HostOptions>(options =>
        options.ShutdownTimeout = TimeSpan.FromSeconds(builder.Configuration.GetValue("Host:ShutdownTimeoutSeconds", 40)));

    builder.Services.AddGatewayInfrastructure(builder.Configuration);
    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
    builder.Services.AddProblemDetails();

    // Swagger UI (se genera bajo demanda; desactivable con Swagger__Enabled=false).
    var swaggerEnabled = builder.Configuration.GetValue("Swagger:Enabled", true);
    if (swaggerEnabled)
    {
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(options => options.SwaggerDoc("v1",
            new OpenApiInfo { Title = "Resilient Webhook & Event Gateway", Version = "v1" }));
    }

    var app = builder.Build();

    app.UseSerilogRequestLogging(options =>
        options.GetLevel = (httpContext, _, ex) =>
            ex is null && httpContext.Request.Path.StartsWithSegments("/health")
                ? Serilog.Events.LogEventLevel.Debug
                : Serilog.Events.LogEventLevel.Information);
    app.UseExceptionHandler();

    // Micro-dashboard de demostración: wwwroot/index.html se sirve en "/".
    app.UseDefaultFiles();
    app.UseStaticFiles();

    if (swaggerEnabled)
    {
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    app.UseHttpMetrics();
    app.UseMiddleware<HmacSignatureMiddleware>();

    app.MapMetrics("/metrics");
    app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = HealthResponseWriter.WriteAsync });
    app.MapWebhookEndpoints();
    app.MapDlqEndpoints();
    app.MapMockReceiverEndpoints();

    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Host terminated unexpectedly");
    return 1;
}
finally
{
    Log.CloseAndFlush();
}

return 0;
