using System.Text.Json.Serialization;

namespace S3UrlServer.Hasura.Models.Responses
{
    public class UpdateProductImagesResponse
    {
        [JsonPropertyName("update_products")]
        public UpdateProductsResult? UpdateProducts { get; set; }
    }
}