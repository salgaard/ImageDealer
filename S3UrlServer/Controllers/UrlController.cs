using Microsoft.AspNetCore.Mvc;
using S3UrlServer.DTO;
using S3UrlServer.Services;

namespace S3UrlServer.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class UrlController : ControllerBase
    {
        private readonly IS3Service _s3Service;
        private readonly ILogger<UrlController> _logger;

        public UrlController(IS3Service s3Service, ILogger<UrlController> logger)
        {
            _s3Service = s3Service;
            _logger = logger;
        }

        [HttpPost("get-upload-url")]
        public IActionResult GetUploadUrl([FromBody] UploadUrlRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.CustomerId) ||
                string.IsNullOrWhiteSpace(request.LineId))
            {
                return BadRequest(new { Error = "Timespan, CustomerId and LineId are required" });
            }

            try
            {
                var presignedPost = _s3Service.CreateFolderUploadPost(
                    request.CustomerId,
                    request.LineId,
                    TimeSpan.FromHours(1),
                    50 * 1024 * 1024 // Max 50MB per file
                );

                return Ok(presignedPost);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating upload URL for {CustomerId}/{LineId}",
                    request.CustomerId, request.LineId);
                return StatusCode(500, new { Error = "Failed to generate upload URL" });
            }
        }
    }
}
