using System.Security.Cryptography;
using System.Text;
using WebhookGateway.Core.Services;

namespace WebhookGateway.UnitTests;

public class HmacSha256SignatureValidatorTests
{
    private const string Secret = "super-secret";
    // Calculado de forma independiente: printf '%s' '{"order":42}' | openssl dgst -sha256 -hmac super-secret
    private const string KnownHex = "dc3d9b6f28800d74f757408894b5eb9dc6c2f19b597aa7b4bb26950421a5c337";
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("{\"order\":42}");

    private readonly HmacSha256SignatureValidator _sut = new();

    [Fact]
    public void ComputeSignature_matches_independent_vector() =>
        Assert.Equal("sha256=" + KnownHex, HmacSha256SignatureValidator.ComputeSignature(Secret, Body));

    [Fact]
    public void Valid_signature_is_accepted() =>
        Assert.True(_sut.IsValid(Body, "sha256=" + KnownHex, Secret));

    [Fact]
    public void Signature_matches_framework_hmac()
    {
        var expected = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Body)).ToLowerInvariant();
        Assert.True(_sut.IsValid(Body, expected, Secret));
    }

    [Fact]
    public void Uppercase_hex_and_prefix_are_accepted() =>
        Assert.True(_sut.IsValid(Body, "SHA256=" + KnownHex.ToUpperInvariant(), Secret));

    [Fact]
    public void Tampered_body_is_rejected() =>
        Assert.False(_sut.IsValid(Encoding.UTF8.GetBytes("{\"order\":43}"), "sha256=" + KnownHex, Secret));

    [Fact]
    public void Wrong_secret_is_rejected() =>
        Assert.False(_sut.IsValid(Body, "sha256=" + KnownHex, "other-secret"));

    [Fact]
    public void Empty_secret_is_rejected() =>
        Assert.False(_sut.IsValid(Body, "sha256=" + KnownHex, string.Empty));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("sha256=")]
    [InlineData("sha256=not-hex-not-hex-not-hex-not-hex-not-hex-not-hex-not-hex-not-hex-")]
    [InlineData("sha1=dc3d9b6f28800d74f757408894b5eb9dc6c2f19b597aa7b4bb26950421a5c337")]
    [InlineData("dc3d9b6f28800d74f757408894b5eb9dc6c2f19b597aa7b4bb26950421a5c337")]
    [InlineData("sha256=dc3d9b6f28800d74f757408894b5eb9dc6c2f19b597aa7b4bb26950421a5c3")]
    public void Malformed_headers_are_rejected(string? header) =>
        Assert.False(_sut.IsValid(Body, header, Secret));
}
