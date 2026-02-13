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

        [JsonPropertyName("order_id")]
        public long? OrderId { get; set; }

        [JsonPropertyName("product_type_id")]
        public long? ProductTypeId { get; set; }

        [JsonPropertyName("order_name")]
        public string? OrderName { get; set; }

        [JsonPropertyName("product_type_name")]
        public string? ProductTypeName { get; set; }

        [JsonPropertyName("failed")]
        public bool Failed { get; set; }

        [JsonPropertyName("ejected")]
        public bool? Ejected { get; set; }

        [JsonPropertyName("production_time_sec")]
        public float ProductionTimeSec { get; set; }

        [JsonPropertyName("data")]
        public object? Data { get; set; }

        [JsonPropertyName("images")]
        public string[]? Images { get; set; }

        [JsonPropertyName("flaws")]
        public string[]? Flaws { get; set; }
    }
}