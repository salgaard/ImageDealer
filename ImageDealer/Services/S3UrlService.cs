using ImageDealer.Models;
using ImageDealer.Models.Keycloak;
using JWT;
using JWT.Serializers;
using Shared.Contracts.Responses;
using Shared.Results;
using Shared.Serialization;
using ImageDealer.Services.BackgroundServices;
using System.Net.Http.Json;

namespace ImageDealer.Services
{
    /// <summary>
    /// Fetches presigned S3 POST URLs from the ImageDealer API for secure uploads.
    /// </summary>
    public interface IS3UrlService
    {
        /// <summary>
        /// Fetches or returns a cached presigned POST URL with rich success/error result;
        /// respects API reachability and skips fetch when API is unreachable.
        /// </summary>
        Task<OperationResult<S3PresignedPost>> GetPresignedPostResultAsync(CancellationToken cancellationToken);
    }

    /// <summary>
    /// Obtains and caches presigned S3 POST URLs from the API, honouring network
    /// health and returning rich success/error results for upload orchestration.
    /// </summary>
    public sealed class S3UrlService : IS3UrlService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<S3UrlService> _logger;
        private readonly INetworkHealthService _networkHealth;
        // Throttles API-unreachable log messages to avoid spam when API is unreachable
        private bool _loggedOfflineForCurrentPeriod;
        private S3PresignedPost? _cachedPresignedPost;
        private DateTime _presignedPostExpiresAt = DateTime.MinValue;
        private readonly SemaphoreSlim _cacheLock = new(1, 1);

        /// <summary>Creates the URL service with HTTP client, logger, and network health.</summary>
        public S3UrlService(HttpClient httpClient, ILogger<S3UrlService> logger, INetworkHealthService networkHealth)
        {
            _httpClient = httpClient;
            _logger = logger;
            _networkHealth = networkHealth;
        }

        /// <summary>
        /// Fetches or returns a cached presigned POST URL with rich success/error result;
        /// respects API reachability and skips fetch when API is unreachable.
        /// </summary>
        public async Task<OperationResult<S3PresignedPost>> GetPresignedPostResultAsync(CancellationToken cancellationToken)
        {
            if (!_networkHealth.IsApiReachable)
            {
                if (!_loggedOfflineForCurrentPeriod)
                {
                    _loggedOfflineForCurrentPeriod = true;
                    _logger.LogWarning("API is unreachable — skipping presigned POST URL fetch until API is reachable");
                }

                return OperationResult<S3PresignedPost>.Failure(
                    "Network",
                    "API is unreachable — presigned POST URL fetch skipped");
            }
            else if (_loggedOfflineForCurrentPeriod)
            {
                _loggedOfflineForCurrentPeriod = false;
            }

            if (IsCacheValid())
                return OperationResult<S3PresignedPost>.Success(_cachedPresignedPost!);

            await _cacheLock.WaitAsync(cancellationToken);

            try
            {
                if (IsCacheValid())
                    return OperationResult<S3PresignedPost>.Success(_cachedPresignedPost!);

                using var response = await _httpClient.GetAsync("get-upload-url", cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    ErrorResponse? error = null;
                    try
                    {
                        error = await response.Content.ReadFromJsonAsync<ErrorResponse>(
                            SharedJsonSerializerContext.Default.ErrorResponse,
                            cancellationToken);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Could not deserialize error response body; using fallback message");
                    }

                    var statusCode = (int)response.StatusCode;
                    var isClientError = statusCode is >= 400 and < 500;
                    var errorCode = !string.IsNullOrWhiteSpace(error?.ErrorCode)
                        ? error.ErrorCode
                        : (isClientError ? "ClientError" : "ServerError");
                    var errorMessage = !string.IsNullOrWhiteSpace(error?.Message)
                        ? error.Message
                        : $"Failed to get presigned URL: {response.StatusCode}";

                    _logger.LogError("Failed to get presigned URL: {StatusCode} - {Message} TraceId: {TraceId}", response.StatusCode, errorMessage, error?.TraceId);

                    return OperationResult<S3PresignedPost>.Failure(
                        errorCode,
                        errorMessage,
                        response.StatusCode);
                }

                var result = await response.Content.ReadFromJsonAsync<S3PresignedPost>(
                    SharedJsonSerializerContext.Default.S3PresignedPost,
                    cancellationToken);

                if (result != null)
                {
                    _cachedPresignedPost = result;
                    _presignedPostExpiresAt = result.ExpiresAtUtc;
                    _logger.LogDebug("Obtained presigned POST URL, expires at {ExpiresAt}", result.ExpiresAtUtc);
                    return OperationResult<S3PresignedPost>.Success(result);
                }

                _logger.LogError("Failed to deserialize presigned POST URL response");
                return OperationResult<S3PresignedPost>.Failure(
                    "Unexpected",
                    "Failed to deserialize presigned POST URL response");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting presigned POST URL");
                return OperationResult<S3PresignedPost>.Failure(
                    "Unexpected",
                    ex.Message);
            }
            finally
            {
                _cacheLock.Release();
            }
        }

        /// <summary>
        /// Returns true if the cached presigned POST is still valid (5-minute safety margin before expiry).
        /// </summary>
        private bool IsCacheValid() =>
            _cachedPresignedPost != null && DateTime.UtcNow < _presignedPostExpiresAt.AddMinutes(-5);
    }
}
