namespace S3UrlServer.Models
{
    public class ExtractedImageInfo
    {
        public string Timestamp { get; set; } = string.Empty;
        public string LaneId { get; set; } = string.Empty;
        public string CavityId { get; set; } = string.Empty;
        public string OriginalFileName { get; set; } = string.Empty;
        public string S3Url { get; set; } = string.Empty;
    }
}
