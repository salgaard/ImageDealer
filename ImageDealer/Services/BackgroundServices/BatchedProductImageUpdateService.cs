using ImageDealer.Models;
using ImageDealer.Services;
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

    public ValueTask EnqueueAsync(string s3Key, CancellationToken cancellationToken = default)
    {
        return _channel.Writer.TryWrite(s3Key)
            ? ValueTask.CompletedTask
            : _channel.Writer.WriteAsync(s3Key, cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => ProcessLoopAsync(stoppingToken);

    private async Task ProcessLoopAsync(CancellationToken ct)
    {
        await ReloadFailedKeysAsync();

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
                }

                bool success = await _updateService.UpdateProductImagesBatchAsync(keys, ct);

                if (success)
                {
                    _logger.LogDebug("Product image batch update succeeded for {Count} keys", keys.Count);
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

    private async Task ReloadFailedKeysAsync()
    {
        try
        {
            if (!File.Exists(_failedKeysPath)) return;

            var json = await File.ReadAllTextAsync(_failedKeysPath);
            var keys = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString);

            if (keys is { Count: > 0 })
            {
                _logger.LogInformation("Re-enqueueing {Count} previously failed product update keys", keys.Count);
                foreach (var key in keys)
                    _channel.Writer.TryWrite(key);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reload failed keys from {Path}", _failedKeysPath);
        }
    }

}
