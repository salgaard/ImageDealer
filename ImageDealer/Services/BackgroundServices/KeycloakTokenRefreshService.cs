using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Services.BackgroundServices
{
    /// <summary>
    /// Periodically refreshes the Keycloak access token (e.g. at ~80% of lifetime)
    /// so API calls keep working; waits for API reachability before refreshing when API is unreachable.
    /// </summary>
    public class KeycloakTokenRefreshService : BackgroundService
    {
        private readonly IKeycloakTokenCache _tokenCache;
        private readonly ILogger<KeycloakTokenRefreshService> _logger;
        private readonly INetworkHealthService _networkHealth;

        /// <summary>Creates the token refresh service with token cache and network health.</summary>
        public KeycloakTokenRefreshService(
            IKeycloakTokenCache tokenCache,
            ILogger<KeycloakTokenRefreshService> logger,
            INetworkHealthService networkHealth)
        {
            _tokenCache = tokenCache;
            _logger = logger;
            _networkHealth = networkHealth;
        }

        /// <summary>
        /// Performs initial auth after a short delay, then periodically refreshes the token at ~80% of lifetime.
        /// </summary>
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Keycloak Token Refresh Background Service starting...");

            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

            if (!_networkHealth.IsApiReachable)
            {
                _logger.LogWarning("API is unreachable — delaying initial Keycloak authentication until API is reachable");
                try
                {
                    await _networkHealth.WaitForOnlineAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    _logger.LogInformation("Token refresh service is stopping before initial authentication");
                    return;
                }
            }

            try
            {
                _logger.LogInformation("Performing initial authentication...");
                await _tokenCache.GetAccessTokenAsync(stoppingToken);
                _logger.LogInformation("Initial authentication successful");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed initial service account login. Will retry...");
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (!_networkHealth.IsApiReachable)
                    {
                        _logger.LogWarning("API is unreachable — skipping Keycloak token refresh until API is reachable");
                        await _networkHealth.WaitForOnlineAsync(stoppingToken);
                        continue;
                    }

                    var expiresAt = _tokenCache.GetTokenExpiresAt();
                    var now = DateTime.UtcNow;

                    if (expiresAt == default)
                    {
                        _logger.LogWarning("No valid token found, attempting authentication...");
                        await _tokenCache.GetAccessTokenAsync(stoppingToken);
                        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
                        continue;
                    }

                    var timeUntilExpiry = expiresAt - now;
                    var refreshTime = timeUntilExpiry * 0.8;

                    if (refreshTime.TotalMilliseconds <= 0)
                    {
                        _logger.LogWarning("Token needs immediate refresh");
                        await _tokenCache.RefreshTokenAsync(stoppingToken);
                    }
                    else
                    {
                        _logger.LogInformation(
                            "Token valid until {ExpiresAt}. Next refresh in {Minutes:F2} minutes",
                            expiresAt.ToLocalTime(),
                            refreshTime.TotalMinutes);

                        await Task.Delay(refreshTime, stoppingToken);
                        await _tokenCache.RefreshTokenAsync(stoppingToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("Token refresh service is stopping");
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in token refresh background service. Will retry in 1 minute.");
                    await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
                }
            }

            _logger.LogInformation("Keycloak Token Refresh Background Service stopped");
        }

        /// <summary>
        /// Logs the start and delegates to base.
        /// </summary>
        public override Task StartAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Keycloak Refresh Token Background Service is starting");
            return base.StartAsync(cancellationToken);
        }

        /// <summary>
        /// Logs the stop and delegates to base.
        /// </summary>
        public override Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Keycloak Refresh Token Background Service is stopping");
            return base.StopAsync(cancellationToken);
        }
    }
}
