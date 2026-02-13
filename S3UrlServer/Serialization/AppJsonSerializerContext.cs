using S3UrlServer.Controllers;
using S3UrlServer.Hasura.GraphQL;
using S3UrlServer.Hasura.Models.Requests;
using S3UrlServer.Hasura.Models.Responses;
using S3UrlServer.Models;
using S3UrlServer.Services;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace S3UrlServer.Serialization
{
    [JsonSerializable(typeof(GraphQLRequest<InsertProductVariables>))]
    [JsonSerializable(typeof(GraphQLResponse<InsertProductResponse>))]
    [JsonSerializable(typeof(InsertProductResponse))]
    [JsonSerializable(typeof(InsertProductsResult))]
    [JsonSerializable(typeof(GraphQLRequest<UpdateProductImagesVariables>))]
    [JsonSerializable(typeof(GraphQLResponse<UpdateProductImagesResponse>))]
    [JsonSerializable(typeof(GraphQLError))]
    [JsonSerializable(typeof(List<GraphQLError>))]
    [JsonSerializable(typeof(UpdateProductImagesVariables))]
    [JsonSerializable(typeof(UpdateProductImagesResponse))]
    [JsonSerializable(typeof(UpdateProductsResult))]
    [JsonSerializable(typeof(Product))]
    [JsonSerializable(typeof(Product[]))]
    [JsonSerializable(typeof(List<Product>))]
    [JsonSerializable(typeof(ProductImageUpdateResult))]
    [JsonSerializable(typeof(Dictionary<string, object>))]
    [JsonSerializable(typeof(Dictionary<string, string>))]
    [JsonSourceGenerationOptions(
            PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true)]
    public partial class AppJsonSerializerContext : JsonSerializerContext
    {
    }
}