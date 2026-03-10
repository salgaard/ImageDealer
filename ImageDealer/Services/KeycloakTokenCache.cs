using ImageDealer.Models.Keycloak;
using ImageDealer.Services.BackgroundServices;
using System;
using System.Collections.Generic;
using System.Text;
using KeycloakConfiguration = ImageDealer.Models.Keycloak.KeycloakConfiguration;

namespace ImageDealer.Services
{
    /// <summary>
    /// Provides a valid access token for API calls, refreshing via Keycloak when
    /// needed and respecting network health.
    /// </summary>
    public interface IKeycloakTokenCache
    {
        /// <summary>Returns a valid access token, performing login or refresh if needed.</summary>
        Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);

        /// <summary>Refreshes the current token via Keycloak.</summary>
        Task RefreshTokenAsync(CancellationToken cancellationToken = default);

        /// <summary>Returns the UTC expiry time of the current token.</summary>
        DateTime GetTokenExpiresAt();
    }

    /// <summary>
    /// In-memory cache of the current Keycloak token; coordinates refresh with
    /// the token refresh service and blocks callers when the network is offline.
    /// </summary>
    public class KeycloakTokenCache : IKeycloakTokenCache
    {
        private readonly IKeycloakService _keycloakService;
        private readonly KeycloakConfiguration _options;
        private readonly ILogger<KeycloakTokenCache> _logger;
        private readonly INetworkHealthService _networkHealth;
        private readonly SemaphoreSlim _semaphore = new(1, 1);

        private TokenResponse? _currentToken;
        private DateTime _expiresAt;

        /// <summary>Creates the token cache with Keycloak service and configuration.</summary>
        public KeycloakTokenCache(
            IKeycloakService keycloakService,
            KeycloakConfiguration options,
            ILogger<KeycloakTokenCache> logger,
            INetworkHealthService networkHealth)
        {
            _keycloakService = keycloakService;
            _options = options;
            _logger = logger;
            _networkHealth = networkHealth;
        }

        /// <summary>
        /// Returns a valid access token, performing login or refresh if needed; blocks until network is online when offline.
        /// </summary>
        public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
        {
            if (!_networkHealth.IsApiReachable)
            {
                _logger.LogWarning("Network offline — delaying Keycloak access token retrieval until connectivity is restored");
                await _networkHealth.WaitForOnlineAsync(cancellationToken);
            }

            await _semaphore.WaitAsync(cancellationToken);
            try
            {
                if (_currentToken == null || IsTokenExpired())
                {
                    if (_currentToken == null)
                    {
                        await LoginAsync(cancellationToken);
                    }
                    else
                    {
                        await RefreshTokenInternalAsync(cancellationToken);
                    }
                }

                return _currentToken?.AccessToken
                    ?? throw new InvalidOperationException(
                        "Failed to obtain access token. Login or refresh may have failed; check logs for HTTP status or error details.");
            }
            finally
            {
                _semaphore.Release();
            }
        }

        /// <summary>
        /// Forces a token refresh; used by the token refresh background service.
        /// </summary>
        public async Task RefreshTokenAsync(CancellationToken cancellationToken = default)
        {
            await _semaphore.WaitAsync(cancellationToken);
            try
            {
                await RefreshTokenInternalAsync(cancellationToken);
            }
            finally
            {
                _semaphore.Release();
            }
        }

        /// <summary>
        /// Returns the UTC time when the current token expires.
        /// </summary>
        public DateTime GetTokenExpiresAt()
        {
            return _expiresAt;
        }

        /// <summary>
        /// Refreshes the token via Keycloak or falls back to re-login on failure.
        /// </summary>
        private async Task RefreshTokenInternalAsync(CancellationToken cancellationToken)
        {
            if (_currentToken == null)
            {
                await LoginAsync(cancellationToken);
                return;
            }

            try
            {
                if (!_networkHealth.IsApiReachable)
                {
                    _logger.LogWarning("Network offline — delaying Keycloak token refresh until connectivity is restored");
                    await _networkHealth.WaitForOnlineAsync(cancellationToken);
                }

                _logger.LogInformation("Refreshing token");

                var token = await _keycloakService.RefreshTokenAsync(
                    _currentToken.RefreshToken,
                    cancellationToken);

                _currentToken = token;
                _expiresAt = DateTime.UtcNow.AddSeconds(token.ExpiresIn);

                _logger.LogInformation("Token refreshed. Expires at: {ExpiresAt}", _expiresAt);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to refresh token, attempting re-login");
                await LoginAsync(cancellationToken);
            }
        }

        /// <summary>
        /// Performs initial authentication with username/password and stores the token.
        /// </summary>
        private async Task LoginAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Authenticating: {Username}", _options.Username);

            try
            {
                if (!_networkHealth.IsApiReachable)
                {
                    _logger.LogWarning("Network offline — delaying Keycloak authentication until connectivity is restored");
                    await _networkHealth.WaitForOnlineAsync(cancellationToken);
                }

                var token = await _keycloakService.AuthenticateAsync(
                    _options.Username,
                    _options.Password,
                    cancellationToken);

                _currentToken = token;
                _expiresAt = DateTime.UtcNow.AddSeconds(token.ExpiresIn);

                _logger.LogInformation("Authenticated successfully. Token expires at: {ExpiresAt}", _expiresAt);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to authenticate with Keycloak");
                throw;
            }
        }

        /// <summary>
        /// Returns true if the token expires within the next minute (1-minute safety margin).
        /// </summary>
        private bool IsTokenExpired()
        {
            return _expiresAt <= DateTime.UtcNow.AddMinutes(1);
        }
    }
}
