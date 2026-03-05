using ImageDealer.Models.Keycloak;
using ImageDealer.Services.BackgroundServices;
using System;
using System.Collections.Generic;
using System.Text;
using KeycloakConfiguration = ImageDealer.Models.Keycloak.KeycloakConfiguration;

namespace ImageDealer.Services
{
    public interface IKeycloakTokenCache
    {
        Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);
        Task RefreshTokenAsync(CancellationToken cancellationToken = default);
        DateTime GetTokenExpiresAt();
    }

    public class KeycloakTokenCache : IKeycloakTokenCache
    {
        private readonly IKeycloakService _keycloakService;
        private readonly KeycloakConfiguration _options;
        private readonly ILogger<KeycloakTokenCache> _logger;
        private readonly INetworkHealthService _networkHealth;
        private readonly SemaphoreSlim _semaphore = new(1, 1);

        private TokenResponse? _currentToken;
        private DateTime _expiresAt;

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

        public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
        {
            if (!_networkHealth.IsOnline)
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
                    ?? throw new InvalidOperationException("Failed to obtain access token");
            }
            finally
            {
                _semaphore.Release();
            }
        }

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

        public DateTime GetTokenExpiresAt()
        {
            return _expiresAt;
        }

        private async Task RefreshTokenInternalAsync(CancellationToken cancellationToken)
        {
            if (_currentToken == null)
            {
                await LoginAsync(cancellationToken);
                return;
            }

            try
            {
                if (!_networkHealth.IsOnline)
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

        private async Task LoginAsync(CancellationToken cancellationToken)
        {
            try
            {
                if (!_networkHealth.IsOnline)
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
            _logger.LogInformation("Authenticating: {Username}", _options.Username);

        }

        private bool IsTokenExpired()
        {
            return _expiresAt <= DateTime.UtcNow.AddMinutes(1);
        }
    }
}
