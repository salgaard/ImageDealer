using ImageDealer.Models;
using ImageDealer.Models.Keycloak;
using ImageDealer.Serialization;
using System.Text.Json;

namespace ImageDealer.Services
{
    /// <summary>
    /// Performs OpenID Connect authentication and token refresh against Keycloak.
    /// </summary>
    public interface IKeycloakService
    {
        /// <summary>Authenticates with Keycloak using username/password and returns the token response.</summary>
        Task<TokenResponse> AuthenticateAsync(string username, string password, CancellationToken cancellationToken = default);

        /// <summary>Refreshes the access token using the refresh token and returns the new token response.</summary>
        Task<TokenResponse> RefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// HTTP client wrapper that calls Keycloak token endpoints for initial
    /// login and refresh, with structured logging and error handling.
    /// </summary>
    public class KeycloakService : IKeycloakService
    {
        private readonly HttpClient _httpClient;
        private readonly KeycloakConfiguration _options;
        private readonly ILogger<KeycloakService> _logger;

        /// <summary>Creates the Keycloak service with HTTP client and configuration.</summary>
        public KeycloakService(
            HttpClient httpClient,
            KeycloakConfiguration options,
            ILogger<KeycloakService> logger)
        {
            _httpClient = httpClient;
            _options = options;
            _logger = logger;
        }

        /// <summary>
        /// Authenticates with Keycloak using username/password and returns the token response.
        /// </summary>
        public async Task<TokenResponse> AuthenticateAsync(
            string username,
            string password,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(username);
            ArgumentException.ThrowIfNullOrWhiteSpace(password);
            try
            {
                var formData = new Dictionary<string, string>
                {
                    { "grant_type", "password" },
                    { "client_id", _options.ClientId },
                    { "username", username },
                    { "password", password }
                };

                using var response = await _httpClient.PostAsync(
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

        /// <summary>
        /// Refreshes the access token using the refresh token and returns the new token response.
        /// </summary>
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

                using var response = await _httpClient.PostAsync(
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
