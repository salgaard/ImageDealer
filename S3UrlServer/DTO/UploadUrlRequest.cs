namespace S3UrlServer.DTO
{
    public sealed class UploadUrlRequest
    {
        public string CustomerId { get; set; } = default!;
        public string LineId { get; set; } = default!;
        public string ProgramId { get; set; } = default!;
    }
}
