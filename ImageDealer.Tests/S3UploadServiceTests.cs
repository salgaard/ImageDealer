using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Contracts.Responses;
using Shared.Results;
using Shared.Serialization;

namespace ImageDealer.Tests;

public class S3UploadServiceTests
{
    private sealed class FakeNetworkHealthService : INetworkHealthService
    {
        public bool IsOnline { get; set; } = true;
        public DateTimeOffset? LastCheckUtc => DateTimeOffset.UtcNow;
        public Task WaitForOnlineAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeS3UrlService : IS3UrlService
    {
        public OperationResult<S3PresignedPost> Result { get; set; } =
            OperationResult<S3PresignedPost>.Failure("Network", "offline");

        public Task<S3PresignedPost?> GetPresignedPostAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Result.IsSuccess ? Result.Value : null);

        public Task<OperationResult<S3PresignedPost>> GetPresignedPostResultAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Result);
    }

    private sealed class DummyHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Handler { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.OK);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(Handler(request));
    }

    private static S3UploadService CreateService(
        FakeNetworkHealthService network,
        FakeS3UrlService urlService,
        Func<HttpRequestMessage, HttpResponseMessage>? handler = null)
    {
        var httpHandler = new DummyHandler();
        if (handler != null)
            httpHandler.Handler = handler;

        var client = new HttpClient(httpHandler) { BaseAddress = new Uri("http://localhost/") };
        var logger = NullLogger<S3UploadService>.Instance;
        return new S3UploadService(client, urlService, logger, network);
    }

    [Fact]
    public async Task UploadImageAsync_NetworkOffline_FastFailsWithNetworkUnavailable()
    {
        var network = new FakeNetworkHealthService { IsOnline = false };
        var urlService = new FakeS3UrlService();
        var service = CreateService(network, urlService);

        var result = await service.UploadImageAsync("any", "file.jpg", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(UploadFailureReason.NetworkUnavailable, result.FailureReason);
    }

    [Fact]
    public async Task UploadImageAsync_PresignedClientError_MapsToPresignedUrlError()
    {
        var network = new FakeNetworkHealthService { IsOnline = true };
        var urlService = new FakeS3UrlService
        {
            Result = OperationResult<S3PresignedPost>.Failure(
                "ClientError",
                "bad request",
                HttpStatusCode.BadRequest)
        };

        var service = CreateService(network, urlService);

        var result = await service.UploadImageAsync("any", "file.jpg", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(UploadFailureReason.PresignedUrlError, result.FailureReason);
    }

    [Fact]
    public async Task UploadImageAsync_PresignedServerError_TreatedAsNetworkUnavailable()
    {
        var network = new FakeNetworkHealthService { IsOnline = true };
        var urlService = new FakeS3UrlService
        {
            Result = OperationResult<S3PresignedPost>.Failure(
                "ServerError",
                "boom",
                HttpStatusCode.InternalServerError)
        };

        var service = CreateService(network, urlService);

        var result = await service.UploadImageAsync("any", "file.jpg", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(UploadFailureReason.NetworkUnavailable, result.FailureReason);
    }

    [Fact]
    public async Task UploadImageAsync_FileMissing_ReturnsFileNotFound()
    {
        var network = new FakeNetworkHealthService { IsOnline = true };
        var presigned = new S3PresignedPost
        {
            Url = "http://localhost/upload",
            Fields = new Dictionary<string, string> { ["key"] = "prefix/${filename}" },
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10)
        };

        var urlService = new FakeS3UrlService
        {
            Result = OperationResult<S3PresignedPost>.Success(presigned)
        };

        var service = CreateService(network, urlService);

        var result = await service.UploadImageAsync("non-existent-path", "file.jpg", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(UploadFailureReason.FileNotFound, result.FailureReason);
    }

    [Fact]
    public async Task UploadImageAsync_RemoteError_ReturnsRemoteError()
    {
        var tempFile = Path.GetTempFileName();
        File.WriteAllText(tempFile, "data");

        var network = new FakeNetworkHealthService { IsOnline = true };
        var presigned = new S3PresignedPost
        {
            Url = "http://localhost/upload",
            Fields = new Dictionary<string, string> { ["key"] = "prefix/${filename}" },
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10)
        };

        var urlService = new FakeS3UrlService
        {
            Result = OperationResult<S3PresignedPost>.Success(presigned)
        };

        var service = CreateService(
            network,
            urlService,
            _ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("error", Encoding.UTF8, "text/plain")
            });

        var result = await service.UploadImageAsync(tempFile, "file.jpg", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(UploadFailureReason.RemoteError, result.FailureReason);
    }

    [Fact]
    public async Task UploadImageAsync_SuccessfulUpload_ReturnsSuccessAndS3Key()
    {
        var tempFile = Path.GetTempFileName();
        File.WriteAllText(tempFile, "data");

        var network = new FakeNetworkHealthService { IsOnline = true };
        var presigned = new S3PresignedPost
        {
            Url = "http://localhost/upload",
            Fields = new Dictionary<string, string> { ["key"] = "prefix/${filename}" },
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10)
        };

        var urlService = new FakeS3UrlService
        {
            Result = OperationResult<S3PresignedPost>.Success(presigned)
        };

        var service = CreateService(
            network,
            urlService,
            _ => new HttpResponseMessage(HttpStatusCode.NoContent));

        var result = await service.UploadImageAsync(tempFile, "file.jpg", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(UploadFailureReason.None, result.FailureReason);
        Assert.Equal("prefix/file.jpg", result.S3Key);
    }
}

