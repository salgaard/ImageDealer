using System.Text.Json;
using System.Text.Json.Serialization;

namespace S3UrlServer.Hasura.GraphQL
{
    public class GraphQLError
    {
        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;

        [JsonPropertyName("extensions")]
        public Dictionary<string, JsonElement>? Extensions { get; set; }
    }
}