using ImageDealer.Models;
using ImageDealer.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Services.BackgroundServices;

/// <summary>
/// Periodically moves dead-letter product update keys back for retry after the cooldown expires.
/// Keys are removed from dead-letter, have attempts reset, added to failed, and enqueued.
/// </summary>
public sealed class DeadLetterRetryBackgroundService : BackgroundService
{
    private const int MaxKeysPerScan = 50;
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(60);

    private readonly ImageDealerConfiguration _options;
    private readonly IProductUpdateKeyStore _keyStore;
    private readonly IProductImageUpdateQueue _queue;
    private readonly IProcessingController _processingController;
    private readonly IStatusUpdateNotifier _statusNotifier;
    private readonly ILogger<DeadLetterRetryBackgroundService> _logger;

    /// <summary>Creates the dead-letter retry service with configuration and dependencies.</summary>
    public DeadLetterRetryBackgroundService(
        ImageDealerConfiguration options,
        IProductUpdateKeyStore keyStore,
        IProductImageUpdateQueue queue,
        IProcessingController processingController,
        IStatusUpdateNotifier statusNotifier,
        ILogger<DeadLetterRetryBackgroundService> logger)
    {
        _options = options;
        _keyStore = keyStore;
        _queue = queue;
        _processingController = processingController;
        _statusNotifier = statusNotifier;
        _logger = logger;
    }

    /// <summary>
    /// Runs the main loop: periodically scans dead-letter keys and moves eligible ones back for retry when auto is enabled.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("DeadLetterRetryBackgroundService starting");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_processingController.IsAutoEnabled)
                {
                    await RetryExpiredDeadLetterKeysOnceAsync(stoppingToken);
                }

                await Task.Delay(ScanInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in DeadLetterRetryBackgroundService loop");
                await Task.Delay(ScanInterval, stoppingToken);
            }
        }

        _logger.LogInformation("DeadLetterRetryBackgroundService stopped");
    }

    private async Task RetryExpiredDeadLetterKeysOnceAsync(CancellationToken ct)
    {
        var cooldownSeconds = _options.ProductUpdateDeadLetterCooldownSeconds;
        var cooldown = cooldownSeconds <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(cooldownSeconds);
        var now = DateTime.UtcNow;

        var keysWithTimestamps = await _keyStore.GetDeadLetterKeysWithTimestampsAsync(ct);
        var eligible = keysWithTimestamps
            .Where(k => cooldown == TimeSpan.Zero || (now - k.AddedUtc) >= cooldown)
            .Take(MaxKeysPerScan)
            .Select(k => k.Key)
            .ToList();

        if (eligible.Count == 0)
            return;

        foreach (var key in eligible)
        {
            try
            {
                await _keyStore.RemoveDeadLetterKeysAsync(new[] { key }, ct);
                await _keyStore.ResetAttemptsAsync(new[] { key }, ct);
                await _keyStore.AddFailedKeysAsync(new[] { key }, ct);
                await _queue.EnqueueAsync(key, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to recover dead-letter key {Key} for retry", key);
            }
        }

        _logger.LogInformation("Recovered {Count} dead-letter keys for retry: {Keys}", eligible.Count, string.Join(", ", eligible));
        _statusNotifier.RequestStatusUpdateIfNeeded();
    }
}
