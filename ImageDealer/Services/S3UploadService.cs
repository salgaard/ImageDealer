using ImageDealer.Models;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;

namespace ImageDealer.Services
{
    public interface IS3UploadService
    {
        Task<UploadResult> UploadImageAsync(string filePath, string fileName, CancellationToken cancellationToken);
    }

    public sealed class S3UploadService : IS3UploadService
    {
        private readonly HttpClient _httpClient;
        private readonly IS3UrlService _s3PresignedUrlService;
        private readonly ILogger<S3UploadService> _logger;

        public S3UploadService(HttpClient httpClient, IS3UrlService s3PresignedUrlService, ILogger<S3UploadService> logger)
        {
            _httpClient = httpClient;
            _s3PresignedUrlService = s3PresignedUrlService;
            _logger = logger;
        }

        public async Task<UploadResult> UploadImageAsync(string filePath, string fileName, CancellationToken cancellationToken)
        {
            var presignedPost = await _s3PresignedUrlService.GetPresignedPostAsync(cancellationToken);
            if (presignedPost == null)
            {
                _logger.LogWarning("Could not obtain presigned POST URL for upload");
                return new UploadResult { Success = false };
            }

            if (!File.Exists(filePath))
            {
                _logger.LogWarning("File not found for upload: {FilePath}", filePath);
                return new UploadResult { Success = false };
            }

            try
            {
                using var fileStream = File.OpenRead(filePath);
                using var content = new MultipartFormDataContent();
                string? s3Key = null;
                foreach (var field in presignedPost.Fields)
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

                var fileContent = new StreamContent(fileStream);
                fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
                content.Add(fileContent, "file", fileName);

                var response = await _httpClient.PostAsync(presignedPost.Url, content, cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    _logger.LogDebug("Successfully uploaded {FileName} to S3", fileName);
                    return new UploadResult { Success = true, S3Key = s3Key };
                }
                else
                {
                    var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                    _logger.LogError("Failed to upload {FileName}: {StatusCode} - {Error}",
                        fileName, response.StatusCode, errorContent);
                    return new UploadResult { Success = false };
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading {FileName} to S3", fileName);
                return new UploadResult { Success = false };
            }
        }
    }
}
