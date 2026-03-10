using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ImageDealer.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Services.BackgroundServices;

/// <summary>
/// Abstraction for API reachability and waiting until the API is reachable.
/// </summary>
public interface INetworkHealthService
{
    /// <summary>True when the API health probe has succeeded within the configured threshold.</summary>
    bool IsApiReachable { get; }

    /// <summary>UTC timestamp of the last health probe.</summary>
    DateTimeOffset? LastCheckUtc { get; }
    Task WaitForOnlineAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Periodically probes a configurable endpoint to determine if the API is reachable;
/// used by upload and product-update logic to avoid futile calls.
/// </summary>
public sealed class NetworkHealthService : BackgroundService, INetworkHealthService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ImageDealerConfiguration _options;
    private readonly ILogger<NetworkHealthService> _logger;

    private volatile bool _apiReachable = false;
    private DateTimeOffset? _lastCheckUtc;
    private int _consecutiveFailures;

    private readonly object _stateLock = new();
    private TaskCompletionSource<bool> _onlineTcs = CreateOnlineTcs();

    /// <summary>Creates the network health service with HTTP client factory and configuration.</summary>
    public NetworkHealthService(
        IHttpClientFactory httpClientFactory,
        ImageDealerConfiguration options,
        ILogger<NetworkHealthService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _logger = logger;
    }

    public bool IsApiReachable => _apiReachable;

    public DateTimeOffset? LastCheckUtc => _lastCheckUtc;

    /// <summary>
    /// Runs an initial probe before starting the background loop so dependent services see accurate state at startup.
    /// </summary>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("NetworkHealthService starting");
        try
        {
            await ProbeOnceAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Initial API health probe failed; background loop will retry");
        }

        await base.StartAsync(cancellationToken);
    }

    /// <summary>
    /// Runs the main loop: periodically probes the health endpoint and updates API reachable state.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProbeOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error during network health probe");
            }

            try
            {
                var intervalSeconds = _options.NetworkHealthCheckIntervalSeconds > 0
                    ? _options.NetworkHealthCheckIntervalSeconds
                    : 30;

                await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _logger.LogInformation("NetworkHealthService stopping");
    }

    /// <summary>Returns when the API is considered reachable, or throws if cancelled.</summary>
    public Task WaitForOnlineAsync(CancellationToken cancellationToken)
    {
        if (IsApiReachable)
            return Task.CompletedTask;

        TaskCompletionSource<bool> tcs;
        lock (_stateLock)
        {
            if (IsApiReachable)
                return Task.CompletedTask;

            tcs = _onlineTcs;
        }

        return WaitWithCancellationAsync(tcs.Task, cancellationToken);
    }

    /// <summary>Performs a single HTTP GET to the configured health endpoint and updates online state.</summary>
    private async Task ProbeOnceAsync(CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient("NetworkHealth");
        var endpoint = string.IsNullOrWhiteSpace(_options.NetworkHealthRelativeEndpoint)
            ? "/health"
            : _options.NetworkHealthRelativeEndpoint;

        bool success;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            success = (int)response.StatusCode is >= 200 and < 400;
        }
        catch (HttpRequestException ex)
        {
            _logger.LogDebug(ex, "Network health probe failed: HTTP request error");
            success = false;
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Network health probe failed: request timed out or was canceled");
            success = false;
        }

        var now = DateTimeOffset.UtcNow;
        _lastCheckUtc = now;

        if (success)
        {
            if (!_apiReachable || _consecutiveFailures > 0)
            {
                _logger.LogInformation(
                    "API health check succeeded after {Failures} failures — marking API reachable",
                    _consecutiveFailures);
            }

            _consecutiveFailures = 0;
            SetApiReachable(true);
        }
        else
        {
            _consecutiveFailures++;

            var threshold = _options.NetworkHealthFailureThreshold > 0
                ? _options.NetworkHealthFailureThreshold
                : 3;

            if (_consecutiveFailures >= threshold && _apiReachable)
            {
                _logger.LogWarning(
                    "API health check failed {Failures} times — marking API unreachable",
                    _consecutiveFailures);
                SetApiReachable(false);
            }
        }
    }

    /// <summary>
    /// Updates the API reachable state and completes or resets the WaitForOnline task completion source.
    /// </summary>
    private void SetApiReachable(bool reachable)
    {
        if (_apiReachable == reachable)
            return;

        _apiReachable = reachable;

        lock (_stateLock)
        {
            if (reachable)
            {
                _onlineTcs.TrySetResult(true);
                _onlineTcs = CreateOnlineTcs();
            }
            else
            {
                _onlineTcs.TrySetCanceled();
                _onlineTcs = CreateOnlineTcs();
            }
        }
    }

    /// <summary>
    /// Creates a new task completion source for WaitForOnlineAsync.
    /// </summary>
    private static TaskCompletionSource<bool> CreateOnlineTcs() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Waits for the inner task or cancellation; propagates cancellation to the inner wait.
    /// </summary>
    private static async Task WaitWithCancellationAsync(Task innerTask, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using (cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken)))
        {
            var completed = await Task.WhenAny(innerTask, tcs.Task).ConfigureAwait(false);
            await completed.ConfigureAwait(false);
        }
    }
}

