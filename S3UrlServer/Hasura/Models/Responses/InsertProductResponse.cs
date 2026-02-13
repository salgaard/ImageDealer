using System.Text.Json.Serialization;

namespace S3UrlServer.Hasura.Models.Responses
{
    public class InsertProductResponse
    {
        [JsonPropertyName("insert_products")]
        public InsertProductsResult? InsertProducts { get; set; }
    }
}
