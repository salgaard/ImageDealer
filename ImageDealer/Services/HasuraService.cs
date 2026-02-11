using ImageDealer.Models;
using ImageDealer.Models.Keycloak;
using JWT;
using JWT.Serializers;
using Shared;
using System.Net.Http.Json;
using System.Text.Json;

namespace ImageDealer.Services
{
    public interface IUpdateHasuraService
    {
        Task UpdateHasuraProductAsync(string s3Key, CancellationToken cancellationToken);
    }

    public sealed class HasuraService : IUpdateHasuraService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<HasuraService> _logger;

        public HasuraService(HttpClient httpClient, ILogger<HasuraService> logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public async Task UpdateHasuraProductAsync(string s3Key, CancellationToken cancellationToken)
        {
            try
            {
                var images = new List<string> { s3Key };

                var request = new HttpRequestMessage(HttpMethod.Post, "update-products")
                {
                    Content = JsonContent.Create(images, options: JsonSerializationOptions.Default)
                };

                var response = await _httpClient.SendAsync(request, cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                    _logger.LogError(
                        "Failed to update product images: {StatusCode} - {Error}",
                        response.StatusCode,
                        errorContent);
                    return;
                }

                var result = await response.Content.ReadFromJsonAsync<List<JsonElement>>(
                    JsonSerializationOptions.Default,
                    cancellationToken);

                _logger.LogInformation(
                    "Successfully updated product images. Processed {Count} groups",
                    result?.Count ?? 0);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating product for S3 key: {S3Key}", s3Key);
            }
        }
    }
}
