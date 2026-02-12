namespace S3UrlServer.Models
{
    public class ProductImageUpdateResult
    {
        public int TotalGroups { get; set; }
        public int SuccessfulUpdates { get; set; }
        public int TotalAffectedRows { get; set; }
        public List<string> Errors { get; set; } = new();
        public bool HasErrors => Errors.Any();
        public bool IsFullSuccess => SuccessfulUpdates == TotalGroups;
    }
}
