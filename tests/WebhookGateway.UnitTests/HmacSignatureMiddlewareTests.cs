using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using WebhookGateway.Api.Middleware;
using WebhookGateway.Core.Abstractions;
using WebhookGateway.Core.Options;
using WebhookGateway.Core.Services;

namespace WebhookGateway.UnitTests;

public class HmacSignatureMiddlewareTests
{
    private const string DefaultSecret = "default-secret";
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("{\"order\":42}");

    private readonly IGatewayMetrics _metrics = Substitute.For<IGatewayMetrics>();
    private bool _nextCalled;
    private string? _bodySeenByNext;

    private HmacSignatureMiddleware CreateSut(WebhookSecurityOptions? options = null) => new(
        async ctx =>
        {
            _nextCalled = true;
            using var reader = new StreamReader(ctx.Request.Body);
            _bodySeenByNext = await reader.ReadToEndAsync();
        },
        new HmacSha256SignatureValidator(),
        Options.Create(options ?? new WebhookSecurityOptions { DefaultSecret = DefaultSecret }),
        _metrics,
        NullLogger<HmacSignatureMiddleware>.Instance);

    private static DefaultHttpContext CreateContext(string path, byte[] body, string? signature, string method = "POST")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.Body = new MemoryStream(body);
        context.Request.ContentLength = body.Length;
        context.Response.Body = new MemoryStream();
        if (signature is not null)
            context.Request.Headers[HmacSignatureMiddleware.SignatureHeader] = signature;
        return context;
    }

    [Fact]
    public async Task Valid_signature_passes_and_body_remains_readable()
    {
        var signature = HmacSha256SignatureValidator.ComputeSignature(DefaultSecret, Body);
        var context = CreateContext("/api/v1/webhooks/github", Body, signature);

        await CreateSut().InvokeAsync(context);

        Assert.True(_nextCalled);
        Assert.Equal("{\"order\":42}", _bodySeenByNext);
    }

    [Fact]
    public async Task Invalid_signature_returns_401_and_skips_pipeline()
    {
        var context = CreateContext("/api/v1/webhooks/github", Body, "sha256=" + new string('0', 64));

        await CreateSut().InvokeAsync(context);

        Assert.False(_nextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        _metrics.Received(1).WebhookRejected("invalid_signature");
    }

    [Fact]
    public async Task Missing_signature_returns_401()
    {
        var context = CreateContext("/api/v1/webhooks/github", Body, signature: null);

        await CreateSut().InvokeAsync(context);

        Assert.False(_nextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        _metrics.Received(1).WebhookRejected("missing_signature");
    }

    [Fact]
    public async Task Source_specific_secret_takes_precedence_over_default()
    {
        var options = new WebhookSecurityOptions { DefaultSecret = DefaultSecret };
        options.SourceSecrets["stripe"] = "stripe-secret";

        var signedWithDefault = CreateContext("/api/v1/webhooks/stripe", Body,
            HmacSha256SignatureValidator.ComputeSignature(DefaultSecret, Body));
        await CreateSut(options).InvokeAsync(signedWithDefault);
        Assert.Equal(StatusCodes.Status401Unauthorized, signedWithDefault.Response.StatusCode);

        var signedWithSource = CreateContext("/api/v1/webhooks/stripe", Body,
            HmacSha256SignatureValidator.ComputeSignature("stripe-secret", Body));
        await CreateSut(options).InvokeAsync(signedWithSource);
        Assert.True(_nextCalled);
    }

    [Fact]
    public async Task Oversized_payload_returns_413()
    {
        var options = new WebhookSecurityOptions { DefaultSecret = DefaultSecret, MaxBodyBytes = 8 };
        var context = CreateContext("/api/v1/webhooks/github", Body, "sha256=x");

        await CreateSut(options).InvokeAsync(context);

        Assert.False(_nextCalled);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("/health", "GET")]
    [InlineData("/api/v1/dlq", "GET")]
    [InlineData("/api/v1/webhooks/github", "GET")]
    public async Task Other_routes_are_not_validated(string path, string method)
    {
        var context = CreateContext(path, [], signature: null, method);

        await CreateSut().InvokeAsync(context);

        Assert.True(_nextCalled);
    }
}
