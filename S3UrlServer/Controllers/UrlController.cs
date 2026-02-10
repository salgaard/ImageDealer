using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using S3UrlServer.Models;
using S3UrlServer.Services;
using System.Text.Json;

[ApiController]
[Route("api/[controller]")]
public class UrlController : ControllerBase
{
    private readonly IS3Service _s3Service;
    private readonly ILogger<UrlController> _logger;
    private readonly IUserContext _userContext;

    public UrlController(IS3Service s3Service, ILogger<UrlController> logger, IUserContext userContext)
    {
        _s3Service = s3Service;
        _logger = logger;
        _userContext = userContext;
    }

    [HttpGet("get-upload-url")]
    public IActionResult GetUploadUrl()
    {
        if (!_userContext.HasClaims)
            return Unauthorized("Missing Hasura claims");

        var customerId = _userContext.CustomerId;
        var lineId = _userContext.ProductionLineId;

        try
        {
            var presignedPost = _s3Service.CreateFolderUploadPost(
                customerId,
                lineId,
                TimeSpan.FromHours(1),
                50 * 1024 * 1024 // 50 MB
            );

            return Ok(presignedPost);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating upload URL for {CustomerId}/{LineId}",
                customerId, lineId);
            return StatusCode(500, new { Error = "Failed to generate upload URL" });
        }
    }
}
