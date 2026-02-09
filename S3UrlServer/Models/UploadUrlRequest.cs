namespace S3UrlServer.Models
{
    public class UploadUrlRequest
    {
        public string CustomerId { get; set; } = default!;
        public string LineId { get; set; } = default!;
    }

}
