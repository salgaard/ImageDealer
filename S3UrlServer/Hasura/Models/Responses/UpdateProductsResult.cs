using System.Text.Json.Serialization;

namespace S3UrlServer.Hasura.Models.Responses
{
    public class UpdateProductsResult
    {
        [JsonPropertyName("affected_rows")]
        public int AffectedRows { get; set; }

        [JsonPropertyName("returning")]
        public List<Product> Returning { get; set; } = new();
    }
}