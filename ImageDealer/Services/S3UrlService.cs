using ImageDealer.Models;
using ImageDealer.Models.Keycloak;
using JWT;
using JWT.Serializers;
using Shared.Contracts.Responses;
using Shared.Serialization;
using ImageDealer.Services.BackgroundServices;
using System.Net.Http.Json;

namespace ImageDealer.Services
{
    public interface IS3UrlService
    {
        Task<S3PresignedPost?> GetPresignedPostAsync(CancellationToken cancellationToken);
    }

    public sealed class S3UrlService : IS3UrlService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<S3UrlService> _logger;
        private readonly INetworkHealthService _networkHealth;
        private bool _loggedOfflineForCurrentPeriod;
        private S3PresignedPost? _cachedPresignedPost;
        private DateTime _presignedPostExpiresAt = DateTime.MinValue;
        private readonly SemaphoreSlim _cacheLock = new(1, 1);

        public S3UrlService(HttpClient httpClient, ILogger<S3UrlService> logger, INetworkHealthService networkHealth)
        {
            _httpClient = httpClient;
            _logger = logger;
            _networkHealth = networkHealth;
        }

        public async Task<S3PresignedPost?> GetPresignedPostAsync(CancellationToken cancellationToken)
        {
            if (!_networkHealth.IsOnline)
            {
                if (!_loggedOfflineForCurrentPeriod)
                {
                    _loggedOfflineForCurrentPeriod = true;
                    _logger.LogWarning("Network offline — skipping presigned POST URL fetch until connectivity is restored");
                }

                return null;
            }
            else if (_loggedOfflineForCurrentPeriod)
            {
                // Reset once we detect the network is back.
                _loggedOfflineForCurrentPeriod = false;
            }

            if (_cachedPresignedPost != null && DateTime.UtcNow < _presignedPostExpiresAt.AddMinutes(-5))
                return _cachedPresignedPost;

            await _cacheLock.WaitAsync(cancellationToken);

            try
            {
                if (_cachedPresignedPost != null && DateTime.UtcNow < _presignedPostExpiresAt.AddMinutes(-5))
                    return _cachedPresignedPost;

                var response = await _httpClient.GetAsync("get-upload-url", cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError("Failed to get presigned URL: {StatusCode}", response.StatusCode);
                    return null;
                }

                var result = await response.Content.ReadFromJsonAsync<S3PresignedPost>(
                    SharedJsonSerializerContext.Default.S3PresignedPost,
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
            finally
            {
                _cacheLock.Release();
            }
        }
    }
}
