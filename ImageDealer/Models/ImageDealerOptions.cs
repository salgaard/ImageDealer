using ImageDealer.Services;

namespace ImageDealer.Models
{
    public sealed class ImageDealerOptions
    {
        public const string SectionName = "ImageDealer";
        public string BasePath { get; set; }
        public string IncomingFolder { get; set; }
        public string ProcessingFolder { get; set; }
        public string CompressedFolder { get; set; }
        public string FailedFolder { get; set; }
        public int CompressionQuality { get; set; }
        public double[]? TransparencyBackground { get; set; }
        public int MaxConcurrentCompressions { get; set; }
        public int MaxConcurrentUploads { get; set; }
        public int ProcessingIntervalMs { get; set; }
        public int UploadRetryDelayMs { get; set; }
        public int MaxRetryAttempts { get; set; }
        public int FileStableSeconds { get; set; }
        public int BatchSize { get; set; }
        public string S3UrlServerEndpoint { get; set; }
        public string CustomerId { get; set; }
        public string LineId { get; set; }
        public string NamedPipeName { get; set; }
        public bool EnableNamedPipeSecurity { get; set; }
        public string? NamedPipeAuthToken { get; set; }
        public string[]? AllowedPipeUserSids { get; set; }
    }
}