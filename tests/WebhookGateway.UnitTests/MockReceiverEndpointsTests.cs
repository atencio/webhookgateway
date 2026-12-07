using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using WebhookGateway.Api.Endpoints;

namespace WebhookGateway.UnitTests;

public class MockReceiverEndpointsTests
{
    private static HttpRequest CreateRequest(string? json = null)
    {
        var context = new DefaultHttpContext();
        if (json is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            context.Request.Body = new MemoryStream(bytes);
            context.Request.ContentLength = bytes.Length;
        }
        return context.Request;
    }

    private static int StatusOf(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode!.Value;

    [Fact]
    public async Task Fail_rate_one_in_query_returns_500() =>
        Assert.Equal(500, StatusOf(await MockReceiverEndpoints.Handle(CreateRequest(), 1, 0, CancellationToken.None)));

    [Fact]
    public async Task Fail_rate_zero_returns_200() =>
        Assert.Equal(200, StatusOf(await MockReceiverEndpoints.Handle(CreateRequest(), 0, 0, CancellationToken.None)));

    [Fact]
    public async Task No_parameters_and_no_body_returns_200() =>
        Assert.Equal(200, StatusOf(await MockReceiverEndpoints.Handle(CreateRequest(), null, null, CancellationToken.None)));

    [Fact]
    public async Task Fail_rate_is_read_from_body_when_query_is_absent() =>
        Assert.Equal(500, StatusOf(await MockReceiverEndpoints.Handle(
            CreateRequest("{\"mock\":{\"failRate\":1}}"), null, 0, CancellationToken.None)));

    [Fact]
    public async Task Query_takes_precedence_over_body() =>
        Assert.Equal(200, StatusOf(await MockReceiverEndpoints.Handle(
            CreateRequest("{\"mock\":{\"failRate\":1}}"), 0, 0, CancellationToken.None)));

    [Fact]
    public async Task Non_json_body_is_ignored() =>
        Assert.Equal(200, StatusOf(await MockReceiverEndpoints.Handle(
            CreateRequest("not json"), null, null, CancellationToken.None)));

    [Fact]
    public async Task Delay_is_applied()
    {
        var started = DateTime.UtcNow;
        await MockReceiverEndpoints.Handle(CreateRequest(), 0, 120, CancellationToken.None);
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(100));
    }
}
