using ImageDealer.Logging;
using ImageDealer.Models;
using ImageDealer.Models.Keycloak;
using ImageDealer.Serialization;
using System.Text.Json;

namespace ImageDealer.Services
{
    public interface IKeycloakService
    {
        Task<TokenResponse> AuthenticateAsync(string username, string password, CancellationToken cancellationToken = default);
        Task<TokenResponse> RefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default);
    }

    public class KeycloakService : IKeycloakService
    {
        private readonly HttpClient _httpClient;
        private readonly KeycloakConfiguration _options;
        private readonly ILogger<KeycloakService> _logger;
        private readonly FileLogger _defaultLogger;

        public KeycloakService(
            HttpClient httpClient,
            KeycloakConfiguration options,
            ILogger<KeycloakService> logger,
            [FromKeyedServices("default")] FileLogger defaultLogger)
        {
            _httpClient = httpClient;
            _options = options;
            _logger = logger;
            _defaultLogger = defaultLogger;
        }

        public async Task<TokenResponse> AuthenticateAsync(
            string username,
            string password,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var formData = new Dictionary<string, string>
                {
                    { "grant_type", "password" },
                    { "client_id", _options.ClientId },
                    { "username", username },
                    { "password", password }
                };

                var response = await _httpClient.PostAsync(
                    _options.AuthEndpoint,
                    new FormUrlEncodedContent(formData),
                    cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                    _logger.LogError("Keycloak authentication failed: {StatusCode} - {Error}",
                        response.StatusCode, errorContent);
                    _defaultLogger.Log("Keycloak authentication failed", "ERROR");
                    throw new HttpRequestException(
                        $"Authentication failed: {response.StatusCode}");
                }

                var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                var token = JsonSerializer.Deserialize(responseBody, AppJsonSerializerContext.Default.TokenResponse);

                if (token == null || string.IsNullOrEmpty(token.AccessToken))
                {
                    _defaultLogger.Log("Invalid token received from Keycloak", "ERROR");
                    throw new InvalidOperationException("Invalid token received from Keycloak");
                }

                _defaultLogger.Log("User authenticated successfully", "SUCCESS");
                _logger.LogInformation("User {Username} authenticated successfully", username);
                return token;
            }
            catch(Exception ex)
            {
                _defaultLogger.Log($"An error occurred during authentication for user {ex.Message}", "ERROR");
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

                var formData = new Dictionary<string, string>
                {
                    { "grant_type", "refresh_token" },
                    { "client_id", _options.ClientId },
                    { "refresh_token", refreshToken }
                };

                var response = await _httpClient.PostAsync(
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
