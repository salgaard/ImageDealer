using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace S3UrlServer.Services
{
    public interface IHasuraService
    {
        Task<JsonElement> PostAsync(string query, object variables);
    }
    public class HasuraService : IHasuraService
    {
        private readonly HttpClient _httpClient;
        private readonly JsonSerializerOptions _jsonOptions;
        private readonly ILogger<HasuraService> _logger;

        public HasuraService(HttpClient httpClient, ILogger<HasuraService> logger)
        {
            _httpClient = httpClient;

            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = null,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
            };
            _logger = logger;
        }

        public async Task<JsonElement> PostAsync(string query, object variables)
        {
            try
            {
                var requestBody = new
                {
                    query,
                    variables
                };

                var json = JsonSerializer.Serialize(requestBody, _jsonOptions);

                using var request = new HttpRequestMessage(HttpMethod.Post, "")
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };

                using var response = await _httpClient.SendAsync(request);
                response.EnsureSuccessStatusCode();

                var resultJson = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(resultJson);

                if (doc.RootElement.TryGetProperty("errors", out var errors))
                {
                    _logger.LogError("GraphQL errors: {Errors}", errors.ToString());
                }

                return doc.RootElement.GetProperty("data");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in PostAsync");
                return new JsonElement();
            }
        }
    }
}
