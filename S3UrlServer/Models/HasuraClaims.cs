using System.Text.Json.Serialization;

namespace S3UrlServer.Models
{
    public class HasuraClaims
    {
        [JsonPropertyName("x-hasura-production-line-id")]
        public string ProductionLineId { get; set; }

        [JsonPropertyName("x-hasura-customer-id")]
        public string CustomerId { get; set; }
    }
}
