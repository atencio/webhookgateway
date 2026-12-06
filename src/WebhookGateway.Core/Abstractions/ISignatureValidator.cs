namespace WebhookGateway.Core.Abstractions;

public interface ISignatureValidator
{
    /// <param name="payload">Cuerpo crudo de la petición (bytes exactos recibidos).</param>
    /// <param name="signatureHeader">Valor de X-Hub-Signature-256, formato "sha256=&lt;hex&gt;".</param>
    bool IsValid(ReadOnlySpan<byte> payload, string? signatureHeader, string secret);
}
