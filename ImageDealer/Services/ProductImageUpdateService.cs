using ImageDealer.Models;
using Shared.Contracts.Requests;
using Shared.Contracts.Responses;
using Shared.Results;
using Shared.Serialization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.IO;

namespace ImageDealer.Services
{
    /// <summary>
    /// Sends batched product image update requests to the ImageDealer API
    /// to associate S3 keys with product records.
    /// </summary>
    public interface IProductImageUpdateService
    {
        /// <summary>
        /// Sends a batch of S3 keys to the Products API and returns a structured result with success/error details.
        /// </summary>
        Task<OperationResult<UpdateProductImagesResponse>> UpdateProductImagesBatchAsyncResult(
            List<string> s3Keys,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Calls the Products API to update product records with S3 image keys in
    /// batches, parsing responses and mapping HTTP/validation errors to results.
    /// </summary>
    public sealed class ProductImageUpdateService : IProductImageUpdateService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<ProductImageUpdateService> _logger;

        /// <summary>Creates the product update service with HTTP client and logger.</summary>
        public ProductImageUpdateService(HttpClient httpClient, ILogger<ProductImageUpdateService> logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        /// <summary>
        /// Sends a batch of S3 keys to the Products API and returns a structured result with success/error details.
        /// </summary>
        public async Task<OperationResult<UpdateProductImagesResponse>> UpdateProductImagesBatchAsyncResult(
            List<string> s3Keys,
            CancellationToken cancellationToken)
        {
            try
            {
                var request = new UpdateProductImagesRequest
                {
                    Images = s3Keys
                };

                var response = await _httpClient.PostAsJsonAsync(
                    "update-products",
                    request,
                    SharedJsonSerializerContext.Default.UpdateProductImagesRequest,
                    cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    var error = await response.Content.ReadFromJsonAsync(
                        SharedJsonSerializerContext.Default.ErrorResponse,
                        cancellationToken);

                    _logger.LogError(
                        "Failed to update product images: {StatusCode} - {Message}",
                        response.StatusCode,
                        error?.Message ?? "Unknown error");

                    var errorCode = !string.IsNullOrWhiteSpace(error?.ErrorCode)
                        ? error.ErrorCode
                        : ((int)response.StatusCode) is >= 400 and < 500 ? "Validation" : "ServerError";

                    return OperationResult<UpdateProductImagesResponse>.Failure(
                        errorCode,
                        error?.Message ?? $"HTTP {(int)response.StatusCode}",
                        response.StatusCode);
                }

                var apiResult = await response.Content.ReadFromJsonAsync(
                    SharedJsonSerializerContext.Default.UpdateProductImagesResponse,
                    cancellationToken);

                if (apiResult == null)
                {
                    _logger.LogError("Received null response from API");
                    return OperationResult<UpdateProductImagesResponse>.Failure(
                        "Unexpected",
                        "Received null response from API");
                }

                if (apiResult.IsPartialSuccess)
                {
                    _logger.LogWarning(
                        "Partial success updating product images: {Successful}/{Total} succeeded. Errors: {Errors}",
                        apiResult.Successful,
                        apiResult.GroupsProcessed,
                        string.Join(", ", apiResult.Errors ?? new List<string>()));
                }
                else if (apiResult.IsFullFailure)
                {
                    _logger.LogError(
                        "All product image updates failed: {Failed}/{Total} failed. Errors: {Errors}",
                        apiResult.Failed,
                        apiResult.GroupsProcessed,
                        string.Join(", ", apiResult.Errors ?? new List<string>()));
                }
                else
                {
                    _logger.LogInformation(
                        "Successfully updated product images: {Message}, Affected rows: {Rows}",
                        apiResult.Message,
                        apiResult.AffectedRows);
                }

                var isSuccess = apiResult.IsSuccess || apiResult.IsPartialSuccess;
                return isSuccess
                    ? OperationResult<UpdateProductImagesResponse>.Success(apiResult)
                    : OperationResult<UpdateProductImagesResponse>.Failure(
                        "Unexpected",
                        !string.IsNullOrWhiteSpace(apiResult.Message)
                            ? apiResult.Message
                            : string.Join(", ", apiResult.Errors ?? new List<string>()));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating product images for {Count} keys", s3Keys.Count);
                var errorCode = ClassifyException(ex);
                return OperationResult<UpdateProductImagesResponse>.Failure(
                    errorCode,
                    ex.Message);
            }
        }

        /// <summary>
        /// Maps an exception to a short error code (Timeout, Network, Validation, or Unexpected) for API responses.
        /// </summary>
        private static string ClassifyException(Exception ex)
        {
            while (ex.InnerException is { } inner &&
                   (ex is AggregateException ||
                    ex is HttpRequestException ||
                    ex is TaskCanceledException ||
                    ex is IOException))
            {
                ex = inner;
            }

            if (ex is TaskCanceledException || ex is TimeoutException)
                return "Timeout";

            if (ex is HttpRequestException)
                return "Network";

            if (ex is IOException || ex is SocketException)
                return "Network";

            return "Unexpected";
        }
    }
}