using System.Net;
using System.Net.Http;
using System.Text.Json;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Contracts.Responses;
using Shared.Results;
using Shared.Serialization;

namespace ImageDealer.Tests;

public class S3UrlServiceTests
{
    private sealed class FakeNetworkHealthService : INetworkHealthService
    {
        public bool IsApiReachable { get; set; } = true;
        public DateTimeOffset? LastCheckUtc => DateTimeOffset.UtcNow;
        public Task WaitForOnlineAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class DummyHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Handler { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.OK);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(Handler(request));
    }

    private static S3UrlService CreateService(
        FakeNetworkHealthService network,
        Func<HttpRequestMessage, HttpResponseMessage>? handler = null)
    {
        var httpHandler = new DummyHandler();
        if (handler != null)
            httpHandler.Handler = handler;

        var client = new HttpClient(httpHandler) { BaseAddress = new Uri("http://localhost/") };
        var logger = NullLogger<S3UrlService>.Instance;
        return new S3UrlService(client, logger, network);
    }

    [Fact]
    public async Task GetPresignedPostResultAsync_NetworkOffline_ReturnsFailure()
    {
        var network = new FakeNetworkHealthService { IsApiReachable = false };
        var service = CreateService(network);

        var result = await service.GetPresignedPostResultAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("Network", result.ErrorCode);
    }

    [Fact]
    public async Task GetPresignedPostResultAsync_HttpSuccess_ReturnsCachedResult()
    {
        var expiresAt = DateTime.UtcNow.AddHours(1);
        var presigned = new S3PresignedPost
        {
            Url = "https://s3.example.com/upload",
            Fields = new Dictionary<string, string> { ["key"] = "test" },
            ExpiresAtUtc = expiresAt
        };

        var network = new FakeNetworkHealthService { IsApiReachable = true };
        var service = CreateService(network, _ =>
        {
            var json = JsonSerializer.Serialize(presigned, SharedJsonSerializerContext.Default.S3PresignedPost);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            };
        });

        var result = await service.GetPresignedPostResultAsync(CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal("https://s3.example.com/upload", result.Value.Url);
    }

    [Fact]
    public async Task GetPresignedPostResultAsync_HttpError_ReturnsFailure()
    {
        var network = new FakeNetworkHealthService { IsApiReachable = true };
        var service = CreateService(network, _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var result = await service.GetPresignedPostResultAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("ServerError", result.ErrorCode);
    }

    [Fact]
    public async Task GetPresignedPostResultAsync_ClientError_ReturnsFailure()
    {
        var network = new FakeNetworkHealthService { IsApiReachable = true };
        var service = CreateService(network, _ => new HttpResponseMessage(HttpStatusCode.BadRequest));

        var result = await service.GetPresignedPostResultAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("ClientError", result.ErrorCode);
    }

    [Fact]
    public async Task GetPresignedPostResultAsync_ErrorResponseBody_SurfacesApiMessage()
    {
        var error = new ErrorResponse { Message = "Missing Hasura claims", ErrorCode = "Unauthorized" };
        var body = JsonSerializer.Serialize(error, SharedJsonSerializerContext.Default.ErrorResponse);

        var network = new FakeNetworkHealthService { IsApiReachable = true };
        var service = CreateService(network, _ =>
            new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
            });

        var result = await service.GetPresignedPostResultAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("Unauthorized", result.ErrorCode);
        Assert.Equal("Missing Hasura claims", result.ErrorMessage);
    }

    [Fact]
    public async Task GetPresignedPostResultAsync_WhenCachedAndValid_DoesNotRefetch()
    {
        var expiresAt = DateTime.UtcNow.AddHours(1);
        var presigned = new S3PresignedPost
        {
            Url = "https://s3.example.com/upload",
            Fields = new Dictionary<string, string> { ["key"] = "test" },
            ExpiresAtUtc = expiresAt
        };

        var fetchCount = 0;
        var network = new FakeNetworkHealthService { IsApiReachable = true };
        var service = CreateService(network, _ =>
        {
            fetchCount++;
            var json = JsonSerializer.Serialize(presigned, SharedJsonSerializerContext.Default.S3PresignedPost);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            };
        });

        var result1 = await service.GetPresignedPostResultAsync(CancellationToken.None);
        var result2 = await service.GetPresignedPostResultAsync(CancellationToken.None);

        Assert.True(result1.IsSuccess);
        Assert.True(result2.IsSuccess);
        Assert.Equal(1, fetchCount);
    }
}
