using System.Text.Json.Serialization;

namespace S3UrlServer.Hasura.Models.Requests
{
    public class InsertProductVariables
    {

        [JsonPropertyName("lane")]
        public int Lane { get; set; }

        [JsonPropertyName("cavity")]
        public int Cavity { get; set; }

        [JsonPropertyName("time")]
        public DateTimeOffset Timestamp { get; set; }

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
        public string? Data { get; set; }

        [JsonPropertyName("images")]
        public string[]? Images { get; set; }
    }
}