namespace S3UrlServer.Models
{
    public sealed class S3PresignedPost
    {
        public string Url { get; init; } = default!;
        public IReadOnlyDictionary<string, string> Fields { get; init; } = default!;
        public DateTime ExpiresAtUtc { get; init; }
    }
}
