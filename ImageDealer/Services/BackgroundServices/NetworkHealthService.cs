using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ImageDealer.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Services.BackgroundServices;

public interface INetworkHealthService
{
    bool IsOnline { get; }
    DateTimeOffset? LastCheckUtc { get; }
    Task WaitForOnlineAsync(CancellationToken cancellationToken);
}

public sealed class NetworkHealthService : BackgroundService, INetworkHealthService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ImageDealerConfiguration _options;
    private readonly ILogger<NetworkHealthService> _logger;

    // Start conservatively as OFFLINE until we have a confirmed successful probe.
    private volatile bool _isOnline = false;
    private DateTimeOffset? _lastCheckUtc;
    private int _consecutiveFailures;

    private readonly object _stateLock = new();
    private TaskCompletionSource<bool> _onlineTcs = CreateOnlineTcs();

    public NetworkHealthService(
        IHttpClientFactory httpClientFactory,
        ImageDealerConfiguration options,
        ILogger<NetworkHealthService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _logger = logger;
    }

    public bool IsOnline => _isOnline;

    public DateTimeOffset? LastCheckUtc => _lastCheckUtc;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("NetworkHealthService starting");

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

    public Task WaitForOnlineAsync(CancellationToken cancellationToken)
    {
        if (IsOnline)
            return Task.CompletedTask;

        TaskCompletionSource<bool> tcs;
        lock (_stateLock)
        {
            if (IsOnline)
                return Task.CompletedTask;

            tcs = _onlineTcs;
        }

        return WaitWithCancellationAsync(tcs.Task, cancellationToken);
    }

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
        catch (HttpRequestException)
        {
            success = false;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            success = false;
        }

        var now = DateTimeOffset.UtcNow;
        _lastCheckUtc = now;

        if (success)
        {
            if (!_isOnline || _consecutiveFailures > 0)
            {
                _logger.LogInformation(
                    "Network health check succeeded after {Failures} failures — marking ONLINE",
                    _consecutiveFailures);
            }

            _consecutiveFailures = 0;
            SetOnline(true);
        }
        else
        {
            _consecutiveFailures++;

            var threshold = _options.NetworkHealthFailureThreshold > 0
                ? _options.NetworkHealthFailureThreshold
                : 3;

            if (_consecutiveFailures >= threshold && _isOnline)
            {
                _logger.LogWarning(
                    "Network health check failed {Failures} times — marking OFFLINE",
                    _consecutiveFailures);
                SetOnline(false);
            }
        }
    }

    private void SetOnline(bool online)
    {
        if (_isOnline == online)
            return;

        _isOnline = online;

        lock (_stateLock)
        {
            if (online)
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

    private static TaskCompletionSource<bool> CreateOnlineTcs() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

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

