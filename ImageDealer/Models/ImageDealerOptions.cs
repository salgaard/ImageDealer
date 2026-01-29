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
        public int MaxConcurrentCompressions { get; set; } = 2;
        public int MaxConcurrentUploads { get; set; } = 2;
        public int ProcessingIntervalMs { get; set; } = 1000;
        public int UploadRetryDelayMs { get; set; } = 5000;
        public int MaxRetryAttempts { get; set; } = 3;

        public string S3UrlServerEndpoint { get; set; } = "http://localhost:5277";
        public string CustomerId { get; set; } = "default";
        public string LineId { get; set; } = "default";
        public string ProgramId { get; set; } = "default";

        public string NamedPipeName { get; set; } = "ImageDealerPipe";
    }
}
