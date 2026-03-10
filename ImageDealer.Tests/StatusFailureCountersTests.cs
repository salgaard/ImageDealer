using System.Reflection;
using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using ImageDealer.Tests.Fakes;
using ImageDealer.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImageDealer.Tests;

public class StatusFailureCountersTests
{
    private static void SetConsecutiveFailures(CompressionRetryBackgroundService service, int value)
    {
        var field = typeof(CompressionRetryBackgroundService)
            .GetField("_consecutiveFailures", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(service, value);
    }

    private static void SetConsecutiveFailures(UploadStagingRetryBackgroundService service, int value)
    {
        var field = typeof(UploadStagingRetryBackgroundService)
            .GetField("_consecutiveFailures", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(service, value);
    }

    private static void SetConsecutiveFailures(UploadRetryBackgroundService service, int value)
    {
        var field = typeof(UploadRetryBackgroundService)
            .GetField("_consecutiveFailures", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(service, value);
    }

    private static void SetConsecutiveFailures(BatchedProductImageUpdateService service, int value)
    {
        var field = typeof(BatchedProductImageUpdateService)
            .GetField("_consecutiveFailures", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(service, value);
    }

    [Fact]
    public void ReturnsCorrectAggregatedValues_FromAllFourServices()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var controller = new ProcessingControllerService();

        var statusNotifier = new StatusUpdateNotifier();
        var compressionRetry = new CompressionRetryBackgroundService(
            options, controller, statusNotifier, NullLogger<CompressionRetryBackgroundService>.Instance);
        var uploadStagingRetry = new UploadStagingRetryBackgroundService(
            options, controller, statusNotifier, NullLogger<UploadStagingRetryBackgroundService>.Instance);
        var uploadRetry = new UploadRetryBackgroundService(
            options, controller, statusNotifier, NullLogger<UploadRetryBackgroundService>.Instance);
        var productUpdate = CreateBatchedProductImageUpdateService(options);

        SetConsecutiveFailures(compressionRetry, 5);
        SetConsecutiveFailures(uploadStagingRetry, 3);
        SetConsecutiveFailures(uploadRetry, 4);
        SetConsecutiveFailures(productUpdate, 7);

        var counters = new StatusFailureCounters(compressionRetry, uploadStagingRetry, uploadRetry, productUpdate);

        Assert.Equal(5, counters.CompressionRetryFailures);
        Assert.Equal(3, counters.UploadStagingRetryFailures);
        Assert.Equal(4, counters.UploadRetryFailures);
        Assert.Equal(7, counters.ProductUpdateFailures);
    }

    [Fact]
    public void WhenServicesAreNull_ReturnsZero()
    {
        var counters = new StatusFailureCounters(null, null, null, null);

        Assert.Equal(0, counters.CompressionRetryFailures);
        Assert.Equal(0, counters.UploadStagingRetryFailures);
        Assert.Equal(0, counters.UploadRetryFailures);
        Assert.Equal(0, counters.ProductUpdateFailures);
    }

    [Fact]
    public void WhenOneServiceIsNull_ReturnsZeroForThatService()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var controller = new ProcessingControllerService();

        var statusNotifier = new StatusUpdateNotifier();
        var compressionRetry = new CompressionRetryBackgroundService(
            options, controller, statusNotifier, NullLogger<CompressionRetryBackgroundService>.Instance);
        SetConsecutiveFailures(compressionRetry, 2);

        var counters = new StatusFailureCounters(compressionRetry, null, null, null);

        Assert.Equal(2, counters.CompressionRetryFailures);
        Assert.Equal(0, counters.UploadStagingRetryFailures);
        Assert.Equal(0, counters.UploadRetryFailures);
        Assert.Equal(0, counters.ProductUpdateFailures);
    }

    private static BatchedProductImageUpdateService CreateBatchedProductImageUpdateService(ImageDealerConfiguration options)
    {
        var keyStore = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);
        var productUpdate = new FakeProductImageUpdateService();
        var networkHealth = new FakeNetworkHealthService();
        networkHealth.SetApiReachable(true);
        var statusNotifier = new StatusUpdateNotifier();
        return new BatchedProductImageUpdateService(
            options,
            NullLogger<BatchedProductImageUpdateService>.Instance,
            keyStore,
            productUpdate,
            networkHealth,
            statusNotifier);
    }
}
