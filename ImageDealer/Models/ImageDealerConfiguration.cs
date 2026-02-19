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
        public int CompressionQuality { get; set; }
        public double[]? TransparencyBackground { get; set; }
        public int MaxConcurrentCompressions { get; set; }
        public int MaxConcurrentUploads { get; set; }
        public int ProcessingIntervalMs { get; set; }
        public int UploadRetryDelayMs { get; set; }
        public int MaxRetryAttempts { get; set; }
        public int FileStableSeconds { get; set; }
        public int BatchSize { get; set; }
        public string S3UrlServerEndpoint { get; set; } = string.Empty;
        public string CustomerId { get; set; } = string.Empty;
        public string LineId { get; set; } = string.Empty;
        public string NamedPipeName { get; set; } = string.Empty;
        public bool EnableNamedPipeSecurity { get; set; }
        public string? NamedPipeAuthToken { get; set; }
        public string[]? AllowedPipeUserSids { get; set; }
    }
}