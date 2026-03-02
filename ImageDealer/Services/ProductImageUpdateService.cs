using ImageDealer.Models;
using Shared.Contracts.Requests;
using Shared.Serialization;
using System.Net.Http.Json;
using System.Text.Json;

namespace ImageDealer.Services
{
    public interface IProductImageUpdateService
    {
        Task<bool> UpdateProductImagesBatchAsync(List<string> s3Keys, CancellationToken cancellationToken);
    }

    public sealed class ProductImageUpdateService : IProductImageUpdateService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<ProductImageUpdateService> _logger;

        public ProductImageUpdateService(HttpClient httpClient, ILogger<ProductImageUpdateService> logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public async Task<bool> UpdateProductImagesBatchAsync(List<string> s3Keys, CancellationToken cancellationToken)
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
                    return false;
                }

                var result = await response.Content.ReadFromJsonAsync(
                    SharedJsonSerializerContext.Default.UpdateProductImagesResponse,
                    cancellationToken);

                if (result == null)
                {
                    _logger.LogError("Received null response from API");
                    return false;
                }

                if (result.IsPartialSuccess)
                {
                    _logger.LogWarning(
                        "Partial success updating product images: {Successful}/{Total} succeeded. Errors: {Errors}",
                        result.Successful,
                        result.GroupsProcessed,
                        string.Join(", ", result.Errors ?? new List<string>()));
                }
                else
                {
                    _logger.LogInformation(
                        "Successfully updated product images: {Message}, Affected rows: {Rows}",
                        result.Message,
                        result.AffectedRows);
                }

                return result.IsSuccess || result.IsPartialSuccess;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating product images for {Count} keys", s3Keys.Count);
                return false;
            }
        }
    }
}