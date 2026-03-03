using System;
using System.Collections.Generic;
using System.Text;
using ImageDealer.Services;

namespace ImageDealer.Services.BackgroundServices
{
    public class KeycloakTokenRefreshService : BackgroundService
    {
        private readonly IKeycloakTokenCache _tokenCache;
        private readonly ILogger<KeycloakTokenRefreshService> _logger;
        private readonly INetworkHealthService _networkHealth;

        public KeycloakTokenRefreshService(
            IKeycloakTokenCache tokenCache,
            ILogger<KeycloakTokenRefreshService> logger,
            INetworkHealthService networkHealth)
        {
            _tokenCache = tokenCache;
            _logger = logger;
            _networkHealth = networkHealth;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Keycloak Token Refresh Background Service starting...");

            // Initial delay to let the service fully start
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

            // Wait for network before initial authentication, if needed
            if (!_networkHealth.IsOnline)
            {
                _logger.LogWarning("Network offline — delaying initial Keycloak authentication until connectivity is restored");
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

            // Initial authentication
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
                    if (!_networkHealth.IsOnline)
                    {
                        _logger.LogWarning("Network offline — skipping Keycloak token refresh until connectivity is restored");
                        await _networkHealth.WaitForOnlineAsync(stoppingToken);
                        continue;
                    }

                    var expiresAt = _tokenCache.GetTokenExpiresAt();
                    var now = DateTime.UtcNow;

                    if (expiresAt == default)
                    {
                        // No token yet, try to get one
                        _logger.LogWarning("No valid token found, attempting authentication...");
                        await _tokenCache.GetAccessTokenAsync(stoppingToken);
                        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
                        continue;
                    }

                    // Calculate when to refresh (at 80% of token lifetime)
                    var timeUntilExpiry = expiresAt - now;
                    var refreshTime = timeUntilExpiry * 0.8;

                    if (refreshTime.TotalMilliseconds <= 0)
                    {
                        // Token already needs refresh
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

        public override Task StartAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Keycloak Refresh Token Background Service is starting");
            return base.StartAsync(cancellationToken);
        }

        public override Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Keycloak Refresh Token Background Service is stopping");
            return base.StopAsync(cancellationToken);
        }
    }
}
