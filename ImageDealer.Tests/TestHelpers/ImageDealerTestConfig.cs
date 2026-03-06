using ImageDealer.Models;

namespace ImageDealer.Tests.TestHelpers;

internal static class ImageDealerTestConfig
{
    public static string CreateTempBasePath()
        => Path.Combine(Path.GetTempPath(), "ImageDealerTests", Guid.NewGuid().ToString("N"));

    public static ImageDealerConfiguration CreateDefaultOptions(string basePath)
    {
        Directory.CreateDirectory(basePath);

        return new ImageDealerConfiguration
        {
            BasePath = basePath,
            IncomingFolder = "incoming",
            CompressingFolder = "compressing",
            UploadableFolder = "uploadable",
            CompressionFailedFolder = "compression-failed",
            UploadFailedFolder = "upload-failed",
            UploadStagingFailedFolder = "upload-staging-failed",
            PendingProductUpdatesFileName = "pending.json",
            FailedProductUpdatesFileName = "failed.json",
            ProductUpdateAttemptsFileName = "attempts.json",
            DeadLetterProductUpdatesFileName = "deadletter.json",
            ProductUpdateDeadLetterCooldownSeconds = 10,
            CompressionRetryMetadataFileName = "compression-retries.json",
            UploadRetryMetadataFileName = "upload-retries.json",
            CompressionRetryCooldownSeconds = 10,
            UploadRetryCooldownSeconds = 10,
            ProductUpdateBatchSize = 10,
            ProductUpdateFlushIntervalMs = 100,
            ProductUpdateMaxRetries = 1,
            ProductUpdateRetryBaseDelayMs = 10,
            ProductUpdateMaxLifetimeAttempts = 3,
            MaxConsecutiveFailuresBeforeEscalation = 3
        };
    }
}

