using ImageDealer.Models;
using Shared.Contracts.Responses;
using Shared.Results;
using System;
using System.Net.Http;
using ImageDealer.Services.BackgroundServices;

namespace ImageDealer.Services
{
    /// <summary>
    /// Abstraction for uploading a single image file to S3 via presigned POST.
    /// </summary>
    public interface IS3UploadService
    {
        Task<UploadResult> UploadImageAsync(string filePath, string fileName, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Uploads compressed images to S3 using presigned POST URLs from the API,
    /// respecting network health and returning structured success/failure results.
    /// </summary>
    public sealed class S3UploadService : IS3UploadService
    {
        private readonly HttpClient _httpClient;
        private readonly IS3UrlService _s3PresignedUrlService;
        private readonly ILogger<S3UploadService> _logger;
        private readonly INetworkHealthService _networkHealth;

        /// <summary>Creates the upload service with HTTP client, presigned URL service, and network health.</summary>
        public S3UploadService(
            HttpClient httpClient,
            IS3UrlService s3PresignedUrlService,
            ILogger<S3UploadService> logger,
            INetworkHealthService networkHealth)
        {
            _httpClient = httpClient;
            _s3PresignedUrlService = s3PresignedUrlService;
            _logger = logger;
            _networkHealth = networkHealth;
        }

        /// <summary>
        /// Uploads a single image file to S3 via presigned POST, checking network health
        /// and returning a structured result with success/failure reason.
        /// </summary>
        public async Task<UploadResult> UploadImageAsync(string filePath, string fileName, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            try
            {
                if (!_networkHealth.IsApiReachable)
                {
                    _logger.LogWarning("API is unreachable — fast-failing upload for {FileName} with NetworkUnavailable", fileName);
                    return new UploadResult
                    {
                        Success = false,
                        FailureReason = UploadFailureReason.NetworkUnavailable
                    };
                }

                var presignedResult = await _s3PresignedUrlService.GetPresignedPostResultAsync(cancellationToken);
                if (!presignedResult.IsSuccess || presignedResult.Value == null)
                {
                    var code = presignedResult.ErrorCode ?? "Unknown";

                    if (string.Equals(code, "ClientError", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogError("Presigned POST URL request returned client error for {FileName}: {Error}", fileName, presignedResult.ErrorMessage);
                        return new UploadResult
                        {
                            Success = false,
                            FailureReason = UploadFailureReason.PresignedUrlError
                        };
                    }

                    _logger.LogWarning("Could not obtain presigned POST URL for upload for {FileName}: {ErrorCode} - {ErrorMessage}",
                        fileName,
                        code,
                        presignedResult.ErrorMessage);

                    return new UploadResult
                    {
                        Success = false,
                        FailureReason = UploadFailureReason.NetworkUnavailable
                    };
                }

                if (!File.Exists(filePath))
                {
                    _logger.LogWarning("File not found for upload: {FilePath}", filePath);
                    return new UploadResult
                    {
                        Success = false,
                        FailureReason = UploadFailureReason.FileNotFound
                    };
                }

                using var fileStream = File.OpenRead(filePath);
                var (content, s3Key) = BuildMultipartContent(presignedResult.Value, fileName, fileStream);

                HttpResponseMessage response;
                try
                {
                    using (content)
                    {
                        response = await _httpClient.PostAsync(presignedResult.Value.Url, content, cancellationToken);
                    }
                }
                catch (HttpRequestException ex)
                {
                    _logger.LogError(ex, "Network error uploading {FileName} to S3", fileName);
                    return new UploadResult
                    {
                        Success = false,
                        FailureReason = UploadFailureReason.NetworkUnavailable
                    };
                }
                catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    _logger.LogError(ex, "Network timeout uploading {FileName} to S3", fileName);
                    return new UploadResult
                    {
                        Success = false,
                        FailureReason = UploadFailureReason.NetworkUnavailable
                    };
                }

                using (response)
                {
                    if (response.IsSuccessStatusCode)
                    {
                        _logger.LogDebug("Successfully uploaded {FileName} to S3", fileName);
                        return new UploadResult
                        {
                            Success = true,
                            S3Key = s3Key,
                            FailureReason = UploadFailureReason.None
                        };
                    }

                    var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                    _logger.LogError(
                        "Failed to upload {FileName}: {StatusCode} - {Error}",
                        fileName,
                        response.StatusCode,
                        errorContent);

                    return new UploadResult
                    {
                        Success = false,
                        FailureReason = UploadFailureReason.RemoteError
                    };
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error uploading {FileName} to S3", fileName);
                return new UploadResult
                {
                    Success = false,
                    FailureReason = UploadFailureReason.Unknown
                };
            }
        }

        /// <summary>
        /// Builds multipart form content for S3 presigned POST with form fields and file stream.
        /// </summary>
        private static (MultipartFormDataContent content, string? s3Key) BuildMultipartContent(
            S3PresignedPost presigned,
            string fileName,
            Stream fileStream)
        {
            var content = new MultipartFormDataContent();
            string? s3Key = null;

            foreach (var field in presigned.Fields)
            {
                if (field.Key.Equals("key", StringComparison.OrdinalIgnoreCase))
                {
                    s3Key = field.Value.Replace("${filename}", fileName);
                    content.Add(new StringContent(s3Key), field.Key);
                }
                else
                {
                    content.Add(new StringContent(field.Value), field.Key);
                }
            }

            content.Add(new StringContent("image/jpeg"), "Content-Type");
            content.Add(new StreamContent(fileStream), "file", fileName);

            return (content, s3Key);
        }
    }
}
