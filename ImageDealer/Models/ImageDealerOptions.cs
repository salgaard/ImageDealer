using ImageDealer.Services;

namespace ImageDealer.Models
{
    public sealed class ImageDealerOptions
    {
        public const string SectionName = "ImageDealer";
        public string BasePath { get; set; } = @"C:\Images";
        public string IncomingFolder { get; set; } = "incoming";
        public string ProcessingFolder { get; set; } = "processing";
        public string CompressedFolder { get; set; } = "compressed";
        public string FailedFolder { get; set; } = "failed";
        public int CompressionQuality { get; set; } = 85;

        // Compression format options
        public CompressionFormat CompressionFormat { get; set; } = CompressionFormat.Jpeg;
        public double[]? TransparencyBackground { get; set; } = new double[] { 255, 255, 255 };

        public int MaxConcurrentCompressions { get; set; } = 2;
        public int MaxConcurrentUploads { get; set; } = 2;
        public int ProcessingIntervalMs { get; set; } = 1000;
        public int UploadRetryDelayMs { get; set; } = 5000;
        public int MaxRetryAttempts { get; set; } = 3;
        public int FileStableSeconds { get; set; } = 2;
        public int BatchSize { get; set; } = 20;
        public string S3UrlServerEndpoint { get; set; } = "http://localhost:5277";
        public string CustomerId { get; set; } = "1";
        public string LineId { get; set; } = "1";
        public string NamedPipeName { get; set; } = "ImageDealerPipe";
        public bool EnableNamedPipeSecurity { get; set; } = false;
        public string? NamedPipeAuthToken { get; set; }
        public string[]? AllowedPipeUserSids { get; set; }
    }
}