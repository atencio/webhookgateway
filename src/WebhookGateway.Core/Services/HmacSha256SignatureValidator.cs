using System.Security.Cryptography;
using System.Text;
using WebhookGateway.Core.Abstractions;

namespace WebhookGateway.Core.Services;

public sealed class HmacSha256SignatureValidator : ISignatureValidator
{
    public const string Prefix = "sha256=";
    private const int HashSize = 32; // SHA-256

    public bool IsValid(ReadOnlySpan<byte> payload, string? signatureHeader, string secret)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader) || string.IsNullOrEmpty(secret))
            return false;

        var header = signatureHeader.AsSpan().Trim();
        if (!header.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var hex = header[Prefix.Length..];
        if (hex.Length != HashSize * 2)
            return false;

        byte[] provided;
        try
        {
            provided = Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return false;
        }

        Span<byte> expected = stackalloc byte[HashSize];
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload, expected);

        // Comparación en tiempo constante para evitar timing attacks.
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    /// <summary>Calcula la cabecera esperada ("sha256=hex"). Útil para tests y clientes.</summary>
    public static string ComputeSignature(string secret, ReadOnlySpan<byte> payload)
    {
        Span<byte> hash = stackalloc byte[HashSize];
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload, hash);
        return Prefix + Convert.ToHexString(hash).ToLowerInvariant();
    }
}
