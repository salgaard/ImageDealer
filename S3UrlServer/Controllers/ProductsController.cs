using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using S3UrlServer.Services;
using Shared.Contracts.Requests;
using Shared.Contracts.Responses;
using System.Diagnostics;

namespace S3UrlServer.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ProductsController : ControllerBase
    {
        private readonly IProductImageService _productImageService;
        private readonly IUserContext _userContext;
        private readonly ILogger<ProductsController> _logger;

        public ProductsController(
            IProductImageService productImageService,
            IUserContext userContext,
            ILogger<ProductsController> logger)
        {
            _productImageService = productImageService;
            _userContext = userContext;
            _logger = logger;
        }

        [HttpPost("update-products")]
        public async Task<IActionResult> UpdateProductImages(
            [FromBody] UpdateProductImagesRequest request,
            CancellationToken cancellationToken)
        {
            if (!_userContext.HasClaims)
            {
                return Unauthorized(new ErrorResponse
                {
                    Message = "Missing required user claims"
                });
            }

            if (request.Images == null || !request.Images.Any())
            {
                return BadRequest(new ErrorResponse
                {
                    Message = "No images provided"
                });
            }

            try
            {
                var result = await _productImageService.UpdateProductImagesAsync(
                    _userContext.CustomerId,
                    _userContext.ProductionLineId,
                    request.Images,
                    cancellationToken);

                if (result.IsFullSuccess)
                {
                    return Ok(new UpdateProductImagesResponse
                    {
                        Message = "All images updated successfully",
                        AffectedRows = result.TotalAffectedRows,
                        GroupsProcessed = result.TotalGroups
                    });
                }

                if (result.HasErrors)
                {
                    return StatusCode(207, new UpdateProductImagesResponse // 207 Multi-Status
                    {
                        Message = "Partial success",
                        Successful = result.SuccessfulUpdates,
                        Failed = result.Errors.Count,
                        AffectedRows = result.TotalAffectedRows,
                        GroupsProcessed = result.TotalGroups,
                        Errors = result.Errors
                    });
                }

                return Ok(new UpdateProductImagesResponse
                {
                    Message = "Images updated",
                    AffectedRows = result.TotalAffectedRows,
                    GroupsProcessed = result.TotalGroups
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating product images");
                return StatusCode(500, new ErrorResponse
                {
                    Message = "An error occurred processing your request",
                    TraceId = Activity.Current?.Id ?? HttpContext.TraceIdentifier
                });
            }
        }
    }
}