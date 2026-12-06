using WebhookGateway.Core.Models;

namespace WebhookGateway.Core.Abstractions;

/// <summary>Lógica de negocio / reenvío del webhook. Debe lanzar excepción ante cualquier fallo.</summary>
public interface IWebhookProcessor
{
    Task ProcessAsync(WebhookEvent webhookEvent, CancellationToken ct);
}
