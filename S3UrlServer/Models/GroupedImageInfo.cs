namespace S3UrlServer.Models
{
    public class GroupedImageInfo
    {
        public string Timestamp { get; set; } = string.Empty;
        public string LaneId { get; set; } = string.Empty;
        public string CavityId { get; set; } = string.Empty;
        public List<string> S3Urls { get; set; } = new List<string>();
    }
}
