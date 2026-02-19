using ImageDealer.Models.Keycloak;
using System.Text.Json;
using ImageDealer.Models;
using ImageDealer.Serialization;

namespace ImageDealer.Services
{
    public interface IKeycloakService
    {
        Task<TokenResponse> AuthenticateAsync(string username, string password, CancellationToken cancellationToken = default);
        Task<TokenResponse> RefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default);
    }

    public class KeycloakService : IKeycloakService
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly KeycloakConfiguration _options;
        private readonly ILogger<KeycloakService> _logger;

        public KeycloakService(
            IHttpClientFactory httpClientFactory,
            KeycloakConfiguration options,
            ILogger<KeycloakService> logger)
        {
            _httpClientFactory = httpClientFactory;
            _options = options;
            _logger = logger;
        }

        public async Task<TokenResponse> AuthenticateAsync(
            string username,
            string password,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var client = _httpClientFactory.CreateClient();

                var formData = new Dictionary<string, string>
                {
                    { "grant_type", "password" },
                    { "client_id", _options.ClientId },
                    { "username", username },
                    { "password", password }
                };

                var response = await client.PostAsync(
                    _options.AuthEndpoint,
                    new FormUrlEncodedContent(formData),
                    cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                    _logger.LogError("Keycloak authentication failed: {StatusCode} - {Error}",
                        response.StatusCode, errorContent);
                    throw new HttpRequestException(
                        $"Authentication failed: {response.StatusCode}");
                }

                var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                var token = JsonSerializer.Deserialize(responseBody, AppJsonSerializerContext.Default.TokenResponse);

                if (token == null || string.IsNullOrEmpty(token.AccessToken))
                {
                    throw new InvalidOperationException("Invalid token received from Keycloak");
                }

                _logger.LogInformation("User {Username} authenticated successfully", username);
                return token;
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "An error occurred during authentication for user {Username}", username);
                throw;
            }
            
        }

        public async Task<TokenResponse> RefreshTokenAsync(
            string refreshToken,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (string.IsNullOrEmpty(refreshToken))
                {
                    throw new ArgumentException("Refresh token cannot be null or empty", nameof(refreshToken));
                }

                var client = _httpClientFactory.CreateClient();

                var formData = new Dictionary<string, string>
                {
                    { "grant_type", "refresh_token" },
                    { "client_id", _options.ClientId },
                    { "refresh_token", refreshToken }
                };

                var response = await client.PostAsync(
                    _options.AuthEndpoint,
                    new FormUrlEncodedContent(formData),
                    cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                    _logger.LogError("Token refresh failed: {StatusCode} - {Error}",
                        response.StatusCode, errorContent);
                    throw new HttpRequestException(
                        $"Token refresh failed: {response.StatusCode}");
                }

                var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                var token = JsonSerializer.Deserialize(responseBody, AppJsonSerializerContext.Default.TokenResponse);

                if (token == null || string.IsNullOrEmpty(token.AccessToken))
                {
                    throw new InvalidOperationException("Invalid token received from Keycloak");
                }

                _logger.LogInformation("Token refreshed successfully");
                return token;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "An error occured during token refresh");
                throw;
            }
        }
    }
}
