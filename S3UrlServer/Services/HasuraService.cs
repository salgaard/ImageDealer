using S3UrlServer.Hasura.GraphQL;
using S3UrlServer.Hasura.Models.Requests;
using S3UrlServer.Serialization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace S3UrlServer.Services
{
    public interface IHasuraService
    {
        Task<TResponse> ExecuteMutationAsync<TResponse, TVariables>(
            string mutation,
            TVariables variables,
            CancellationToken cancellationToken = default)
            where TResponse : class;
    }

    public class HasuraService : IHasuraService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<HasuraService> _logger;

        public HasuraService(HttpClient httpClient, ILogger<HasuraService> logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public async Task<TResponse> ExecuteMutationAsync<TResponse, TVariables>(
            string mutation,
            TVariables variables,
            CancellationToken cancellationToken = default)
            where TResponse : class
        {
            var requestBody = new GraphQLRequest<TVariables>
            {
                Query = mutation,
                Variables = variables
            };
            var json = JsonSerializer.Serialize(requestBody, AppJsonSerializerContext.Default.GraphQLRequestUpdateProductImagesVariables);

            _logger.LogDebug("Executing GraphQL mutation");

            using var request = new HttpRequestMessage(HttpMethod.Post, "")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var resultJson = await response.Content.ReadAsStringAsync(cancellationToken);

            var graphqlResponse = JsonSerializer.Deserialize<GraphQLResponse<TResponse>>(
                resultJson,
                AppJsonSerializerContext.Default.Options);

            if (graphqlResponse?.Errors?.Any() == true)
            {
                var errorMessages = string.Join("; ", graphqlResponse.Errors.Select(e => e.Message));
                _logger.LogError("GraphQL errors: {Errors}", errorMessages);
                throw new HasuraException(errorMessages, graphqlResponse.Errors);
            }

            return graphqlResponse?.Data ?? throw new HasuraException("GraphQL response contained no data");
        }
    }
}