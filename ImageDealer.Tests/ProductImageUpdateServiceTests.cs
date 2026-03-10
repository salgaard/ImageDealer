using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ImageDealer.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Contracts.Responses;
using Shared.Results;
using Shared.Serialization;

namespace ImageDealer.Tests;

public class ProductImageUpdateServiceTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Handler { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.OK);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(Handler(request));
    }

    private static ProductImageUpdateService CreateService(Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        var fake = new FakeHandler { Handler = handler };
        var client = new HttpClient(fake) { BaseAddress = new Uri("http://localhost/") };
        var logger = NullLogger<ProductImageUpdateService>.Instance;
        return new ProductImageUpdateService(client, logger);
    }

    [Fact]
    public async Task Update_SuccessResponse_MapsToSuccessfulOperationResult()
    {
        var responseBody = JsonSerializer.Serialize(
            new UpdateProductImagesResponse
            {
                Message = "ok",
                AffectedRows = 1
            },
            SharedJsonSerializerContext.Default.UpdateProductImagesResponse);

        var service = CreateService(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            });

        var result = await service.UpdateProductImagesBatchAsyncResult(new List<string> { "k1" }, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(result.ErrorCode);
        Assert.NotNull(result.Value);
        Assert.Equal("ok", result.Value.Message);
    }

    [Fact]
    public async Task Update_PartialSuccess_IsStillSuccessful()
    {
        var apiResult = new UpdateProductImagesResponse
        {
            Successful = 1,
            Failed = 1,
            GroupsProcessed = 2,
            Message = "partial",
            Errors = new List<string> { "e1" }
        };

        var body = JsonSerializer.Serialize(apiResult, SharedJsonSerializerContext.Default.UpdateProductImagesResponse);

        var service = CreateService(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });

        var result = await service.UpdateProductImagesBatchAsyncResult(new List<string> { "k1" }, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(result.ErrorCode);
        Assert.NotNull(result.Value);
        Assert.True(result.Value.IsPartialSuccess);
    }

    [Fact]
    public async Task Update_ClientError_ProducesValidationErrorCode()
    {
        var error = new ErrorResponse { Message = "bad request" };
        var body = JsonSerializer.Serialize(error, SharedJsonSerializerContext.Default.ErrorResponse);

        var service = CreateService(_ =>
            new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });

        var result = await service.UpdateProductImagesBatchAsyncResult(new List<string> { "k1" }, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("Validation", result.ErrorCode);
        Assert.Equal("bad request", result.ErrorMessage);
    }

    [Fact]
    public async Task Update_UnprocessableEntity_422_DeserializesUpdateProductImagesResponse()
    {
        var apiResult = new UpdateProductImagesResponse
        {
            Message = "No products found matching the provided images",
            Failed = 2,
            GroupsProcessed = 2,
            Errors = new List<string> { "e1", "e2" }
        };
        var body = JsonSerializer.Serialize(apiResult, SharedJsonSerializerContext.Default.UpdateProductImagesResponse);

        var service = CreateService(_ =>
            new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });

        var result = await service.UpdateProductImagesBatchAsyncResult(new List<string> { "k1", "k2" }, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("Validation", result.ErrorCode);
        Assert.Equal("No products found matching the provided images", result.ErrorMessage);
    }

    [Fact]
    public async Task Update_ServerError_ProducesServerErrorCode()
    {
        var error = new ErrorResponse { Message = "boom" };
        var body = JsonSerializer.Serialize(error, SharedJsonSerializerContext.Default.ErrorResponse);

        var service = CreateService(_ =>
            new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });

        var result = await service.UpdateProductImagesBatchAsyncResult(new List<string> { "k1" }, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("ServerError", result.ErrorCode);
        Assert.Equal("boom", result.ErrorMessage);
    }

    [Fact]
    public async Task Update_TimeoutException_ClassifiedAsTimeout()
    {
        var handler = new FakeHandler
        {
            Handler = _ => throw new TaskCanceledException("timeout")
        };
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var service = new ProductImageUpdateService(client, NullLogger<ProductImageUpdateService>.Instance);

        var result = await service.UpdateProductImagesBatchAsyncResult(new List<string> { "k1" }, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("Timeout", result.ErrorCode);
    }

    [Fact]
    public async Task Update_HttpRequestException_ClassifiedAsNetwork()
    {
        var handler = new FakeHandler
        {
            Handler = _ => throw new HttpRequestException("network")
        };
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var service = new ProductImageUpdateService(client, NullLogger<ProductImageUpdateService>.Instance);

        var result = await service.UpdateProductImagesBatchAsyncResult(new List<string> { "k1" }, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("Network", result.ErrorCode);
    }
}

