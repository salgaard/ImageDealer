using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using S3UrlServer.Hasura;
using S3UrlServer.Helpers;
using S3UrlServer.Models;
using S3UrlServer.Services;
using System.Text.Json;

namespace S3UrlServer.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class HasuraController : ControllerBase
    {
        private readonly ILogger<HasuraController> _logger;
        private readonly IHasuraService _hasuraService;
        private readonly IUserContext _userContext;

        public HasuraController(ILogger<HasuraController> logger, IHasuraService hasuraService, IUserContext userContext)
        {
            _logger = logger;
            _hasuraService = hasuraService;
            _userContext = userContext;
        }

        [Authorize]
        [HttpPost("update-products")]
        public async Task<IActionResult> UpdateProducts([FromBody] List<string> images)
        {
            if (!_userContext.HasClaims)
                return Unauthorized("Missing Hasura claims");

            var customerId = _userContext.CustomerId;
            var lineId = _userContext.ProductionLineId;

            List<UpdateProductImagesVariables> updateProductImagesVariables = ImageHelper
                .ExtractImageInfo(images)
                .GroupImagesByTimeLaneCavity()
                .Select(info => new UpdateProductImagesVariables
                {
                    CustomerId = customerId,
                    LineId = lineId,
                    Timestamp = DateTimeOffset.Parse(info.Timestamp).UtcDateTime,
                    Lane = int.Parse(info.LaneId),
                    Cavity = int.Parse(info.CavityId),
                    Images = info.S3Urls
                }).ToList();

            List<JsonElement> responses = new List<JsonElement>();
            foreach (var update in updateProductImagesVariables)
            {
                responses.Add(await _hasuraService.PostAsync(Mutations.UpdateProductImages, update));
            }

            return Ok(responses);
        }
    }
}
