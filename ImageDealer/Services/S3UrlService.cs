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
    public interface IS3UrlService
    {
        Task<S3PresignedPost?> GetPresignedPostAsync(CancellationToken cancellationToken);

        /// <summary>
        /// New result-based API that returns rich success/error information
        /// while preserving existing logging side effects.
        /// </summary>
        Task<OperationResult<S3PresignedPost>> GetPresignedPostResultAsync(CancellationToken cancellationToken);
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
            var result = await GetPresignedPostResultAsync(cancellationToken);
            return result.IsSuccess ? result.Value : null;
        }

        public async Task<OperationResult<S3PresignedPost>> GetPresignedPostResultAsync(CancellationToken cancellationToken)
        {
            if (!_networkHealth.IsOnline)
            {
                if (!_loggedOfflineForCurrentPeriod)
                {
                    _loggedOfflineForCurrentPeriod = true;
                    _logger.LogWarning("Network offline — skipping presigned POST URL fetch until connectivity is restored");
                }

                return OperationResult<S3PresignedPost>.Failure(
                    "Network",
                    "Network offline — presigned POST URL fetch skipped");
            }
            else if (_loggedOfflineForCurrentPeriod)
            {
                // Reset once we detect the network is back.
                _loggedOfflineForCurrentPeriod = false;
            }

            if (_cachedPresignedPost != null && DateTime.UtcNow < _presignedPostExpiresAt.AddMinutes(-5))
                return OperationResult<S3PresignedPost>.Success(_cachedPresignedPost);

            await _cacheLock.WaitAsync(cancellationToken);

            try
            {
                if (_cachedPresignedPost != null && DateTime.UtcNow < _presignedPostExpiresAt.AddMinutes(-5))
                    return OperationResult<S3PresignedPost>.Success(_cachedPresignedPost);

                var response = await _httpClient.GetAsync("get-upload-url", cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError("Failed to get presigned URL: {StatusCode}", response.StatusCode);
                    var statusCode = (int)response.StatusCode;
                    var isClientError = statusCode is >= 400 and < 500;
                    var errorCode = isClientError ? "ClientError" : "ServerError";

                    return OperationResult<S3PresignedPost>.Failure(
                        errorCode,
                        $"Failed to get presigned URL: {response.StatusCode}",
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
    }
}
