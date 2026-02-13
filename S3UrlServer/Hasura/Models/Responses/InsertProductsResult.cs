using System.Text.Json.Serialization;

namespace S3UrlServer.Hasura.Models.Responses
{
    public class InsertProductsResult
    {
        [JsonPropertyName("affected_rows")]
        public int AffectedRows { get; set; }

        [JsonPropertyName("returning")]
        public Product[]? Returning { get; set; }
    }
}
