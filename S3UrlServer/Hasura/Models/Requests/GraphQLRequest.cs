using System.Text.Json.Serialization;

namespace S3UrlServer.Hasura.Models.Requests
{
    public class GraphQLRequest<TVariables>
    {
        [JsonPropertyName("query")]
        public string Query { get; set; } = default!;

        [JsonPropertyName("variables")]
        public TVariables Variables { get; set; } = default!;
    }
}
