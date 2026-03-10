using ImageDealer.Models;
using ImageDealer.Services;
using Shared.Results;
using System.Threading.Channels;

namespace ImageDealer.Services.BackgroundServices;

/// <summary>
/// Queue for S3 keys that need to be sent to the Products API; consumed by
/// <see cref="BatchedProductImageUpdateService"/>.
/// </summary>
public interface IProductImageUpdateQueue
{
    /// <summary>
    /// Enqueues an S3 key for batch delivery to the Products API. Keys are persisted
    /// to the pending JSON file for crash safety.
    /// </summary>
    ValueTask EnqueueAsync(string s3Key, CancellationToken cancellationToken = default);
}

/// <summary>
/// Background service that batches S3 keys and sends product image updates to the
/// API, persisting pending/failed/dead-letter keys to JSON and reloading them on startup.
/// </summary>
public sealed class BatchedProductImageUpdateService : BackgroundService, IProductImageUpdateQueue
{
    private readonly Channel<string> _channel;
    private readonly ImageDealerConfiguration _options;
    private readonly ILogger<BatchedProductImageUpdateService> _logger;
    private readonly IProductUpdateKeyStore _keyStore;
    private readonly IProductImageUpdateService _updateService;
    private readonly INetworkHealthService _networkHealth;
    private readonly IStatusUpdateNotifier _statusNotifier;
    private int _consecutiveFailures;

    /// <summary>Creates the batch service with configuration and dependencies.</summary>
    public BatchedProductImageUpdateService(
        ImageDealerConfiguration options,
        ILogger<BatchedProductImageUpdateService> logger,
        IProductUpdateKeyStore keyStore,
        IProductImageUpdateService updateService,
        INetworkHealthService networkHealth,
        IStatusUpdateNotifier statusNotifier)
    {
        _options = options;
        _logger = logger;
        _keyStore = keyStore;
        _updateService = updateService;
        _networkHealth = networkHealth;
        _statusNotifier = statusNotifier;
        _channel = Channel.CreateBounded<string>(new BoundedChannelOptions(1000)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
    }

    /// <summary>
    /// Enqueues an S3 key for batch delivery to the Products API; persists to pending file for crash safety.
    /// </summary>
    public async ValueTask EnqueueAsync(string s3Key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(s3Key);
        if (string.IsNullOrWhiteSpace(s3Key))
            throw new ArgumentException("S3 key cannot be empty.", nameof(s3Key));
        await _keyStore.AddPendingKeysAsync(new[] { s3Key }, cancellationToken);

        if (_channel.Writer.TryWrite(s3Key))
        {
            return;
        }

        await _channel.Writer.WriteAsync(s3Key, cancellationToken);
    }

    /// <summary>
    /// Delegates to the main processing loop.
    /// </summary>
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => ProcessLoopAsync(stoppingToken);

    /// <summary>
    /// Consumes keys from the channel, batches them, and sends updates to the API with retry and dead-letter handling.
    /// </summary>
    private async Task ProcessLoopAsync(CancellationToken ct)
    {
        var startupEnqueued = new HashSet<string>(StringComparer.Ordinal);

        await ReloadPendingKeysAsync(startupEnqueued, ct);
        await ReloadFailedKeysAsync(startupEnqueued, ct);

        var batch = new List<string>(_options.ProductUpdateBatchSize);
        var reader = _channel.Reader;

        try
        {
            while (await reader.WaitToReadAsync(ct))
            {
                _consecutiveFailures = 0;
                batch.Clear();

                while (batch.Count < _options.ProductUpdateBatchSize && reader.TryRead(out var key))
                    batch.Add(key);

                if (batch.Count >= _options.ProductUpdateBatchSize)
                {
                    await FlushBatchWithRetryAsync(batch, ct);
                    continue;
                }

                var deadline = Environment.TickCount64 + _options.ProductUpdateFlushIntervalMs;

                while (batch.Count < _options.ProductUpdateBatchSize)
                {
                    var remaining = deadline - Environment.TickCount64;
                    if (remaining <= 0) break;

                    using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    delayCts.CancelAfter((int)remaining);

                    try
                    {
                        var key = await reader.ReadAsync(delayCts.Token);
                        batch.Add(key);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        break;
                    }
                }

                if (batch.Count > 0)
                    await FlushBatchWithRetryAsync(batch, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (ChannelClosedException)
        {
        }

        batch.Clear();
        while (reader.TryRead(out var leftover))
            batch.Add(leftover);

        if (batch.Count > 0)
        {
            using var shutdownCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            shutdownCts.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                await FlushBatchWithRetryAsync(batch, shutdownCts.Token);
            }
            catch (OperationCanceledException) when (shutdownCts.IsCancellationRequested)
            {
            }
        }
    }

    private async Task FlushBatchWithRetryAsync(List<string> keys, CancellationToken ct)
    {
        var maxAttempts = _options.ProductUpdateMaxRetries + 1;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                if (!_networkHealth.IsApiReachable)
                {
                    _logger.LogWarning(
                        "Network offline — skipping product image batch update for {Count} keys until connectivity is restored",
                        keys.Count);
                    await _networkHealth.WaitForOnlineAsync(ct);
                    continue;
                }

                var result = await _updateService.UpdateProductImagesBatchAsyncResult(keys, ct);

                if (result.IsSuccess)
                {
                    _logger.LogDebug("Product image batch update succeeded for {Count} keys", keys.Count);
                    await _keyStore.RemovePendingKeysAsync(keys, ct);
                    await _keyStore.RemoveFailedKeysAsync(keys, ct);
                    await _keyStore.ResetAttemptsAsync(keys, ct);
                    await _keyStore.RemoveDeadLetterKeysAsync(keys, ct);
                    _statusNotifier.RequestStatusUpdateIfNeeded();
                    return;
                }

                var errorCode = result.ErrorCode ?? "Unexpected";

                if (string.Equals(errorCode, "Validation", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning(
                        "Product image batch update returned VALIDATION failure for {Count} keys — marking as dead-letter and not retrying",
                        keys.Count);

                    await _keyStore.RemovePendingKeysAsync(keys, ct);
                    await _keyStore.RemoveFailedKeysAsync(keys, ct);
                    await _keyStore.AddDeadLetterKeysAsync(keys, ct);
                    _ = await _keyStore.IncrementAttemptsAndClassifyAsync(keys, ct);
                    _statusNotifier.RequestStatusUpdateIfNeeded();
                    return;
                }

                _logger.LogWarning(
                    "Product image batch update returned failure for {Count} keys (attempt {Attempt}/{Max}), ErrorCode={ErrorCode}",
                    keys.Count, attempt, maxAttempts, errorCode);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Product image batch update error for {Count} keys (attempt {Attempt}/{Max})",
                    keys.Count, attempt, maxAttempts);
                _consecutiveFailures++;

                var escalationThreshold = _options.MaxConsecutiveFailuresBeforeEscalation > 0
                    ? _options.MaxConsecutiveFailuresBeforeEscalation
                    : 10;

                if (_consecutiveFailures == escalationThreshold)
                {
                    _logger.LogCritical(
                        "BatchedProductImageUpdateService encountered {Count} consecutive failures — service may be degraded",
                        _consecutiveFailures);
                }
            }

            if (attempt < maxAttempts)
            {
                var delay = _options.ProductUpdateRetryBaseDelayMs * (1 << (attempt - 1));
                await Task.Delay(delay, ct);
            }
        }

        _logger.LogError(
            "Product image batch update failed after {Max} attempts for {Count} keys, persisting to disk",
            maxAttempts, keys.Count);

        await _keyStore.RemovePendingKeysAsync(keys, ct);

        var (toRetry, toDeadLetter) = await _keyStore.IncrementAttemptsAndClassifyAsync(keys, ct);

        if (toDeadLetter.Count > 0)
        {
            await _keyStore.AddDeadLetterKeysAsync(toDeadLetter, ct);
            await _keyStore.RemoveFailedKeysAsync(toDeadLetter, ct);
        }

        if (toRetry.Count == 0)
        {
            _statusNotifier.RequestStatusUpdateIfNeeded();
            return;
        }

        await _keyStore.AddFailedKeysAsync(toRetry, ct);
        _statusNotifier.RequestStatusUpdateIfNeeded();

        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }

        foreach (var key in toRetry)
        {
            _channel.Writer.TryWrite(key);
        }
    }

    /// <summary>
    /// Returns the number of consecutive failures; used for status reporting.
    /// </summary>
    public int GetConsecutiveFailures() => _consecutiveFailures;

    private async Task ReloadPendingKeysAsync(ISet<string> alreadyEnqueued, CancellationToken ct)
    {
        try
        {
            var keys = await _keyStore.GetPendingKeysAsync(ct);
            if (keys.Count == 0) return;

            _logger.LogInformation("Re-enqueueing {Count} pending product update keys", keys.Count);
            foreach (var key in keys)
            {
                if (alreadyEnqueued.Add(key))
                    _channel.Writer.TryWrite(key);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reload pending keys");
        }
    }

    private async Task ReloadFailedKeysAsync(ISet<string> alreadyEnqueued, CancellationToken ct)
    {
        try
        {
            var keys = await _keyStore.GetFailedKeysAsync(ct);
            if (keys.Count == 0) return;

            _logger.LogInformation("Re-enqueueing {Count} previously failed product update keys", keys.Count);

            await _keyStore.AddPendingKeysAsync(keys, ct);

            foreach (var key in keys)
            {
                if (alreadyEnqueued.Add(key))
                    _channel.Writer.TryWrite(key);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reload failed keys");
        }
    }
}
