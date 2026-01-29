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
                string.IsNullOrWhiteSpace(request.LineId) ||
                string.IsNullOrWhiteSpace(request.ProgramId))
            {
                return BadRequest(new { Error = "CustomerId, LineId, and ProgramId are required" });
            }

            try
            {
                var presignedPost = _s3Service.CreateFolderUploadPost(
                    request.CustomerId,
                    request.LineId,
                    request.ProgramId,
                    TimeSpan.FromHours(1), // URL valid for 1 hour
                    50 * 1024 * 1024 // Max 50MB per file
                );

                return Ok(presignedPost);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating upload URL for {CustomerId}/{LineId}/{ProgramId}",
                    request.CustomerId, request.LineId, request.ProgramId);
                return StatusCode(500, new { Error = "Failed to generate upload URL" });
            }
        }
    }
}
