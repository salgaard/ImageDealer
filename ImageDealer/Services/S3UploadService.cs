using System.Net.Http.Json;
using System.Text.Json;
using ImageDealer.Models;

namespace ImageDealer.Services
{
    public interface IS3UploadService
    {
        Task<bool> UploadImageAsync(string filePath, string fileName, CancellationToken cancellationToken);
    }

    public sealed class S3UploadService : IS3UploadService
    {
        private readonly HttpClient _httpClient;
        private readonly ImageDealerOptions _options;
        private readonly ILogger<S3UploadService> _logger;
        private S3PresignedPost? _cachedPresignedPost;
        private DateTime _presignedPostExpiresAt = DateTime.MinValue;

        public S3UploadService(HttpClient httpClient, ImageDealerOptions options, ILogger<S3UploadService> logger)
        {
            _httpClient = httpClient;
            _options = options;
            _logger = logger;
        }

        private async Task<S3PresignedPost?> GetPresignedPostAsync(CancellationToken cancellationToken)
        {
            // Return cached if still valid (with 5 minute buffer)
            if (_cachedPresignedPost != null && DateTime.UtcNow < _presignedPostExpiresAt.AddMinutes(-5))
            {
                return _cachedPresignedPost;
            }

            try
            {
                var request = new
                {
                    CustomerId = _options.CustomerId,
                    LineId = _options.LineId,
                    ProgramId = _options.ProgramId
                };

                var response = await _httpClient.PostAsJsonAsync(
                    $"{_options.S3UrlServerEndpoint}/api/url/get-upload-url",
                    request,
                    cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError("Failed to get presigned URL: {StatusCode}", response.StatusCode);
                    return null;
                }

                var result = await response.Content.ReadFromJsonAsync<S3PresignedPost>(
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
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

        public async Task<bool> UploadImageAsync(string filePath, string fileName, CancellationToken cancellationToken)
        {
            var presignedPost = await GetPresignedPostAsync(cancellationToken);
            if (presignedPost == null)
            {
                _logger.LogWarning("Could not obtain presigned POST URL for upload");
                return false;
            }

            try
            {
                if (!File.Exists(filePath))
                {
                    _logger.LogWarning("File not found for upload: {FilePath}", filePath);
                    return false;
                }

                using var fileStream = File.OpenRead(filePath);
                using var content = new MultipartFormDataContent();

                // Add all fields from presigned POST first (order matters for some S3 implementations)
                foreach (var field in presignedPost.Fields)
                {
                    // Skip "key" field - we'll add it with the actual filename
                    if (field.Key.Equals("key", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    content.Add(new StringContent(field.Value), field.Key);
                }

                // Construct the S3 key with the actual filename
                var keyPrefix = presignedPost.Fields.ContainsKey("key") 
                    ? presignedPost.Fields["key"] 
                    : $"{_options.CustomerId}/{_options.LineId}/{_options.ProgramId}/";
                
                // Ensure key ends with / if it's a prefix
                if (!keyPrefix.EndsWith("/"))
                {
                    keyPrefix += "/";
                }
                var s3Key = keyPrefix + fileName;

                // Add the key field with the actual filename
                content.Add(new StringContent(s3Key), "key");

                // Add the file content - field name must be "file" for presigned POST
                var fileContent = new StreamContent(fileStream);
                fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
                // Use "file" as the form field name for presigned POST uploads
                content.Add(fileContent, "file", fileName);

                var response = await _httpClient.PostAsync(presignedPost.Url, content, cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    _logger.LogInformation("Successfully uploaded {FileName} to S3", fileName);
                    return true;
                }
                else
                {
                    var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                    _logger.LogError("Failed to upload {FileName}: {StatusCode} - {Error}", 
                        fileName, response.StatusCode, errorContent);
                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading {FileName} to S3", fileName);
                return false;
            }
        }
    }

    internal sealed class S3PresignedPost
    {
        public string Url { get; set; } = default!;
        public Dictionary<string, string> Fields { get; set; } = new();
        public DateTime ExpiresAtUtc { get; set; }
    }
}
