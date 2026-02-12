using S3UrlServer.Hasura;
using S3UrlServer.Hasura.Models.Requests;
using S3UrlServer.Hasura.Models.Responses;
using S3UrlServer.Hasura.Mutations;
using S3UrlServer.Helpers;
using S3UrlServer.Models;

namespace S3UrlServer.Services
{
    public interface IProductImageService
    {
        Task<ProductImageUpdateResult> UpdateProductImagesAsync(
            int customerId,
            int lineId,
            List<string> imageS3Paths,
            CancellationToken cancellationToken = default);
    }

    public class ProductImageService : IProductImageService
    {
        private readonly IHasuraService _hasuraService;
        private readonly ILogger<ProductImageService> _logger;

        public ProductImageService(
            IHasuraService hasuraService,
            ILogger<ProductImageService> logger)
        {
            _hasuraService = hasuraService;
            _logger = logger;
        }

        public async Task<ProductImageUpdateResult> UpdateProductImagesAsync(
            int customerId,
            int lineId,
            List<string> imageS3Paths,
            CancellationToken cancellationToken = default)
        {
            var groupedImages = ImageHelper
                .ExtractImageInfo(imageS3Paths)
                .GroupImagesByTimeLaneCavity();

            _logger.LogInformation(
                "Updating {GroupCount} product image groups for customer {CustomerId}, line {LineId}",
                groupedImages.Count, customerId, lineId);

            var results = new List<UpdateProductsResult>();
            var errors = new List<string>();

            var semaphore = new SemaphoreSlim(5);
            var tasks = groupedImages.Select(async group =>
            {
                await semaphore.WaitAsync(cancellationToken);
                try
                {
                    var variables = new UpdateProductImagesVariables
                    {
                        CustomerId = customerId,
                        LineId = lineId,
                        Timestamp = DateTimeOffset.Parse(group.Timestamp),
                        Lane = int.Parse(group.LaneId),
                        Cavity = int.Parse(group.CavityId),
                        Images = group.S3Urls.ToArray()
                    };

                    var response = await _hasuraService.ExecuteMutationAsync<UpdateProductImagesResponse, UpdateProductImagesVariables>(
                        ProductMutations.UpdateProductImages, variables, cancellationToken);

                    return (Result: response.UpdateProducts, Error: (string?)null);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "Failed to update product at {Timestamp}, lane {Lane}, cavity {Cavity}",
                        group.Timestamp, group.LaneId, group.CavityId);
                    return (Result: (UpdateProductsResult?)null, Error: ex.Message);
                }
                finally
                {
                    semaphore.Release();
                }
            });

            var allResults = await Task.WhenAll(tasks);

            foreach (var (result, error) in allResults)
            {
                if (result != null)
                    results.Add(result);
                if (error != null)
                    errors.Add(error);
            }

            var totalAffectedRows = results.Sum(r => r.AffectedRows);

            _logger.LogInformation(
                "Updated {SuccessCount}/{TotalCount} product groups, {AffectedRows} total rows affected",
                results.Count, groupedImages.Count, totalAffectedRows);

            return new ProductImageUpdateResult
            {
                TotalGroups = groupedImages.Count,
                SuccessfulUpdates = results.Count,
                TotalAffectedRows = totalAffectedRows,
                Errors = errors
            };
        }
    }
}