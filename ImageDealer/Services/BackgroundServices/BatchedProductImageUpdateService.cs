using ImageDealer.Models;
using Shared.Serialization;
using System.Text.Json;
using System.Threading.Channels;

namespace ImageDealer.Services.BackgroundServices;

public interface IProductImageUpdateQueue
{
    ValueTask EnqueueAsync(string s3Key, CancellationToken cancellationToken = default);
}

public sealed class BatchedProductImageUpdateService : BackgroundService, IProductImageUpdateQueue
{
    private readonly Channel<string> _channel;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ImageDealerConfiguration _options;
    private readonly ILogger<BatchedProductImageUpdateService> _logger;
    private readonly string _pendingKeysPath;
    private readonly string _failedKeysPath;
    private readonly IProductImageUpdateService _updateService;
    private readonly INetworkHealthService _networkHealth;

    public BatchedProductImageUpdateService(
        IServiceScopeFactory scopeFactory,
        ImageDealerConfiguration options,
        ILogger<BatchedProductImageUpdateService> logger,
        IProductImageUpdateService updateService,
        INetworkHealthService networkHealth)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
        _pendingKeysPath = Path.Combine(options.BasePath, "pending-product-updates.json");
        _failedKeysPath = Path.Combine(options.BasePath, "failed-product-updates.json");

        _updateService = updateService;
        _networkHealth = networkHealth;
        _channel = Channel.CreateBounded<string>(new BoundedChannelOptions(1000)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
    }

    public async ValueTask EnqueueAsync(string s3Key, CancellationToken cancellationToken = default)
    {
        await AddPendingKeysAsync(new[] { s3Key });

        if (_channel.Writer.TryWrite(s3Key))
        {
            return;
        }

        await _channel.Writer.WriteAsync(s3Key, cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => ProcessLoopAsync(stoppingToken);

    private async Task ProcessLoopAsync(CancellationToken ct)
    {
        // Track which keys have been enqueued at startup so we do not double-enqueue
        var startupEnqueued = new HashSet<string>(StringComparer.Ordinal);

        await ReloadPendingKeysAsync(startupEnqueued);
        await ReloadFailedKeysAsync(startupEnqueued);

        var batch = new List<string>(_options.ProductUpdateBatchSize);
        var reader = _channel.Reader;

        try
        {
            while (await reader.WaitToReadAsync(ct))
            {
                batch.Clear();

                while (batch.Count < _options.ProductUpdateBatchSize && reader.TryRead(out var key))
                    batch.Add(key);

                if (batch.Count >= _options.ProductUpdateBatchSize)
                {
                    await FlushBatchWithRetryAsync(batch, ct);
                    continue;
                }

                // Wait for more items until batch is full or the flush interval elapses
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
            // Graceful shutdown
        }
        catch (ChannelClosedException)
        {
            // Channel completed
        }

        // Drain any remaining items on shutdown
        batch.Clear();
        while (reader.TryRead(out var leftover))
            batch.Add(leftover);

        if (batch.Count > 0)
            await FlushBatchWithRetryAsync(batch, CancellationToken.None);
    }

    private async Task FlushBatchWithRetryAsync(List<string> keys, CancellationToken ct)
    {
        var maxAttempts = _options.ProductUpdateMaxRetries + 1;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                if (!_networkHealth.IsOnline)
                {
                    _logger.LogWarning(
                        "Network offline — skipping product image batch update for {Count} keys until connectivity is restored",
                        keys.Count);
                    await _networkHealth.WaitForOnlineAsync(ct);
                    continue;
                }

                bool success = await _updateService.UpdateProductImagesBatchAsync(keys, ct);

                if (success)
                {
                    _logger.LogDebug("Product image batch update succeeded for {Count} keys", keys.Count);
                    await RemovePendingKeysAsync(keys);
                    await RemoveFailedKeysAsync(keys);
                    return;
                }

                _logger.LogWarning(
                    "Product image batch update returned failure for {Count} keys (attempt {Attempt}/{Max})",
                    keys.Count, attempt, maxAttempts);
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
        await RemovePendingKeysAsync(keys);
        await PersistFailedKeysAsync(keys);

        // Re-enqueue failed keys for another attempt later in this runtime
        try
        {
            // Back off a bit before retrying to avoid hammering the API
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }

        foreach (var key in keys)
        {
            _channel.Writer.TryWrite(key);
        }
    }

    private async Task PersistFailedKeysAsync(List<string> keys)
    {
        try
        {
            List<string> existing = [];
            if (File.Exists(_failedKeysPath))
            {
                var json = await File.ReadAllTextAsync(_failedKeysPath);
                existing = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [];
            }

            // Merge and deduplicate
            var set = new HashSet<string>(existing, StringComparer.Ordinal);
            foreach (var key in keys)
                set.Add(key);

            var newJson = JsonSerializer.Serialize(set.ToList(), SharedJsonSerializerContext.Default.ListString);
            await File.WriteAllTextAsync(_failedKeysPath, newJson);

            _logger.LogWarning("Persisted {Count} failed product update keys to {Path}", keys.Count, _failedKeysPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist {Count} failed product update keys to disk: {Keys}",
                keys.Count, string.Join(", ", keys));
        }
    }

    private async Task ReloadPendingKeysAsync(ISet<string> alreadyEnqueued)
    {
        try
        {
            if (!File.Exists(_pendingKeysPath)) return;

            var json = await File.ReadAllTextAsync(_pendingKeysPath);
            var keys = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString);

            if (keys is { Count: > 0 })
            {
                _logger.LogInformation("Re-enqueueing {Count} pending product update keys", keys.Count);
                foreach (var key in keys)
                {
                    if (alreadyEnqueued.Add(key))
                        _channel.Writer.TryWrite(key);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reload pending keys from {Path}", _pendingKeysPath);
        }
    }

    private async Task ReloadFailedKeysAsync(ISet<string> alreadyEnqueued)
    {
        try
        {
            if (!File.Exists(_failedKeysPath)) return;

            var json = await File.ReadAllTextAsync(_failedKeysPath);
            var keys = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString);

            if (keys is { Count: > 0 })
            {
                _logger.LogInformation("Re-enqueueing {Count} previously failed product update keys", keys.Count);

                // Ensure these are represented in the pending file as well for crash-safety
                await AddPendingKeysAsync(keys);

                foreach (var key in keys)
                {
                    if (alreadyEnqueued.Add(key))
                        _channel.Writer.TryWrite(key);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reload failed keys from {Path}", _failedKeysPath);
        }
    }

    private async Task AddPendingKeysAsync(IEnumerable<string> keys)
    {
        try
        {
            List<string> existing = [];
            if (File.Exists(_pendingKeysPath))
            {
                var json = await File.ReadAllTextAsync(_pendingKeysPath);
                existing = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [];
            }

            var set = new HashSet<string>(existing, StringComparer.Ordinal);
            foreach (var key in keys)
                set.Add(key);

            var newJson = JsonSerializer.Serialize(set.ToList(), SharedJsonSerializerContext.Default.ListString);
            await File.WriteAllTextAsync(_pendingKeysPath, newJson);

            _logger.LogDebug("Persisted {Count} pending product update keys to {Path}", keys.Count(), _pendingKeysPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist pending product update keys to disk: {Keys}",
                string.Join(", ", keys));
        }
    }

    private async Task RemovePendingKeysAsync(IEnumerable<string> keys)
    {
        try
        {
            if (!File.Exists(_pendingKeysPath)) return;

            var json = await File.ReadAllTextAsync(_pendingKeysPath);
            var existing = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [];

            if (existing.Count == 0) return;

            var removeSet = new HashSet<string>(keys, StringComparer.Ordinal);
            var remaining = existing.Where(k => !removeSet.Contains(k)).ToList();

            if (remaining.Count == 0)
            {
                File.Delete(_pendingKeysPath);
                _logger.LogDebug("Deleted empty pending product update keys file at {Path}", _pendingKeysPath);
            }
            else
            {
                var newJson = JsonSerializer.Serialize(remaining, SharedJsonSerializerContext.Default.ListString);
                await File.WriteAllTextAsync(_pendingKeysPath, newJson);
                _logger.LogDebug("Updated pending product update keys file at {Path}, remaining keys {Count}", _pendingKeysPath, remaining.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove pending product update keys from disk: {Keys}",
                string.Join(", ", keys));
        }
    }

    private async Task RemoveFailedKeysAsync(IEnumerable<string> keys)
    {
        try
        {
            if (!File.Exists(_failedKeysPath)) return;

            var json = await File.ReadAllTextAsync(_failedKeysPath);
            var existing = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [];

            if (existing.Count == 0) return;

            var removeSet = new HashSet<string>(keys, StringComparer.Ordinal);
            var remaining = existing.Where(k => !removeSet.Contains(k)).ToList();

            if (remaining.Count == 0)
            {
                File.Delete(_failedKeysPath);
                _logger.LogDebug("Deleted empty failed product update keys file at {Path}", _failedKeysPath);
            }
            else
            {
                var newJson = JsonSerializer.Serialize(remaining, SharedJsonSerializerContext.Default.ListString);
                await File.WriteAllTextAsync(_failedKeysPath, newJson);
                _logger.LogDebug("Updated failed product update keys file at {Path}, remaining keys {Count}", _failedKeysPath, remaining.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove failed product update keys from disk: {Keys}",
                string.Join(", ", keys));
        }
    }

}
