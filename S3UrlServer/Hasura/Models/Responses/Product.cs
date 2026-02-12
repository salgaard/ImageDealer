using System.Text.Json.Serialization;

namespace S3UrlServer.Hasura.Models.Responses
{
    public class Product
    {
        [JsonPropertyName("customer_id")]
        public int CustomerId { get; set; }

        [JsonPropertyName("line_id")]
        public int LineId { get; set; }

        [JsonPropertyName("lane")]
        public int Lane { get; set; }

        [JsonPropertyName("cavity")]
        public int Cavity { get; set; }

        [JsonPropertyName("time")]
        public DateTimeOffset Time { get; set; }

        [JsonPropertyName("images")]
        public string[] Images { get; set; } = Array.Empty<string>();
    }
}