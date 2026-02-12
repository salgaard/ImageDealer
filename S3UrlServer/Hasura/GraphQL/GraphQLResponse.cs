using S3UrlServer.Services;
using System.Text.Json.Serialization;

namespace S3UrlServer.Hasura.GraphQL
{
    public class GraphQLResponse<T>
    {
        [JsonPropertyName("data")]
        public T? Data { get; set; }

        [JsonPropertyName("errors")]
        public List<GraphQLError>? Errors { get; set; }
    }
}