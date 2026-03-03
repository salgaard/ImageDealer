using ImageDealer.Services;

namespace ImageDealer.Models
{
    public sealed class ImageDealerConfiguration
    {
        public const string SectionName = "ImageDealer";
        public string BasePath { get; set; } = string.Empty;
        public string IncomingFolder { get; set; } = string.Empty;
        public string ProcessingFolder { get; set; } = string.Empty;
        public string CompressedFolder { get; set; } = string.Empty;
        public string UploadableFolder { get; set; } = string.Empty;
        public string FailedFolder { get; set; } = string.Empty;
        public string CompressionFailedFolder { get; set; } = string.Empty;
        public string UploadFailedFolder { get; set; } = string.Empty;
        public int CompressionQuality { get; set; }
        public double[]? TransparencyBackground { get; set; }
        public int MaxConcurrentCompressions { get; set; }
        public int MaxConcurrentUploads { get; set; }
        public int UploadRetryDelayMs { get; set; }
        public int MaxRetryAttempts { get; set; }
        public int CompressionBatchSize { get; set; }
        public int UploadBatchSize { get; set; }
        public string NamedPipeName { get; set; } = string.Empty;
        public int CompressionBatchDelayMs { get; set; }
        public int MetricsSampleIntervalSeconds { get; set; }
        public int ProductUpdateBatchSize { get; set; } = 50;
        public int ProductUpdateFlushIntervalMs { get; set; } = 5000;
        public int ProductUpdateMaxRetries { get; set; } = 3;
        public int ProductUpdateRetryBaseDelayMs { get; set; } = 2000;
        public bool EnablePerformanceLogging { get; set; } = true;

        public int NetworkHealthCheckIntervalSeconds { get; set; } = 30;
        public int NetworkHealthFailureThreshold { get; set; } = 3;
        public string NetworkHealthRelativeEndpoint { get; set; } = "/";

        public string UploadStagingFailedFolder { get; set; } = string.Empty;
    }
}