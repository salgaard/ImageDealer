using System.Net.Http.Json;
using ImageDealer.Models;
using ImageDealer.Models.Keycloak;
using JWT;
using JWT.Serializers;
using Shared;

namespace ImageDealer.Services
{
    public interface IS3PresignedUrlService
    {
        Task<S3PresignedPost?> GetPresignedPostAsync(CancellationToken cancellationToken);
    }

    public sealed class S3PresignedUrlService : IS3PresignedUrlService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<S3PresignedUrlService> _logger;
        private S3PresignedPost? _cachedPresignedPost;
        private DateTime _presignedPostExpiresAt = DateTime.MinValue;

        public S3PresignedUrlService(HttpClient httpClient, ILogger<S3PresignedUrlService> logger, IKeycloakTokenCache tokenCache)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public async Task<S3PresignedPost?> GetPresignedPostAsync(CancellationToken cancellationToken)
        {
            if (_cachedPresignedPost != null && DateTime.UtcNow < _presignedPostExpiresAt.AddMinutes(-5))
            {
                return _cachedPresignedPost;
            }

            try
            {
                var response = await _httpClient.GetAsync("/api/url/get-upload-url", cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError("Failed to get presigned URL: {StatusCode}", response.StatusCode);
                    return null;
                }

                var result = await response.Content.ReadFromJsonAsync<S3PresignedPost>(
                    JsonSerializationOptions.Default,
                    cancellationToken);
                
                if (result != null)
                {
                    _cachedPresignedPost = result;
                    _presignedPostExpiresAt = result.ExpiresAtUtc;
                    _logger.LogDebug("Obtained presigned POST URL, expires at {ExpiresAt}", result.ExpiresAtUtc);
                }

                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting presigned POST URL");
                return null;
            }
        }
    }
}
