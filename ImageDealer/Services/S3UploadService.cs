using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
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
                // Create the payload
                var request = new
                {
                    CustomerId = _options.CustomerId,
                    LineId = _options.LineId
                };

                // Create JSON content with reflection enabled
                var content = JsonContent.Create(request, options: new JsonSerializerOptions
                {
                    TypeInfoResolver = new DefaultJsonTypeInfoResolver() // enables reflection
                });

                // Post to the API
                var response = await _httpClient.PostAsync(
                    $"{_options.S3UrlServerEndpoint}/api/url/get-upload-url",
                    content,
                    cancellationToken
                );

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError("Failed to get presigned URL: {StatusCode}", response.StatusCode);
                    return null;
                }

                var result = await response.Content.ReadFromJsonAsync<S3PresignedPost>(
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true, TypeInfoResolver = new DefaultJsonTypeInfoResolver() },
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

            if (!File.Exists(filePath))
            {
                _logger.LogWarning("File not found for upload: {FilePath}", filePath);
                return false;
            }

            try
            {
                using var fileStream = File.OpenRead(filePath);
                using var content = new MultipartFormDataContent();

                // Add all fields from presigned POST in the order returned
                foreach (var field in presignedPost.Fields)
                {
                    if (field.Key.Equals("key", StringComparison.OrdinalIgnoreCase))
                    {
                        // Replace ${filename} with actual file name
                        var s3Key = field.Value.Replace("${filename}", fileName);
                        content.Add(new StringContent(s3Key), field.Key);
                    }
                    else
                    {
                        // All other fields must be sent exactly as-is
                        content.Add(new StringContent(field.Value), field.Key);
                    }
                }

                // Add the file itself at the end
                var fileContent = new StreamContent(fileStream);
                fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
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
