using ImageDealer.Models;
using Shared.Results;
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
    private readonly string _attemptsPath;
    private readonly string _deadLetterKeysPath;
    private readonly SemaphoreSlim _pendingFileLock = new(1, 1);
    private readonly SemaphoreSlim _failedFileLock = new(1, 1);
    private readonly SemaphoreSlim _attemptsFileLock = new(1, 1);
    private readonly SemaphoreSlim _deadLetterFileLock = new(1, 1);
    private readonly IProductImageUpdateService _updateService;
    private readonly INetworkHealthService _networkHealth;
    private int _consecutiveFailures;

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
        _pendingKeysPath = Path.Combine(options.BasePath, options.PendingProductUpdatesFileName);
        _failedKeysPath = Path.Combine(options.BasePath, options.FailedProductUpdatesFileName);
        _attemptsPath = Path.Combine(options.BasePath, options.ProductUpdateAttemptsFileName);
        _deadLetterKeysPath = Path.Combine(options.BasePath, options.DeadLetterProductUpdatesFileName);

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
                _consecutiveFailures = 0;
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
        {
            // Best-effort flush on shutdown with a bounded timeout
            using var shutdownCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            shutdownCts.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                await FlushBatchWithRetryAsync(batch, shutdownCts.Token);
            }
            catch (OperationCanceledException) when (shutdownCts.IsCancellationRequested)
            {
                // Give up on remaining items; they are still represented in the pending/failed JSON files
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
                if (!_networkHealth.IsOnline)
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
                    await RemovePendingKeysAsync(keys);
                    await RemoveFailedKeysAsync(keys);

                    // Successful update — clear lifetime attempt counters and any dead-letter entries for these keys
                    await ResetAttemptsAsync(keys);
                    await RemoveDeadLetterKeysAsync(keys);
                    return;
                }

                var errorCode = result.ErrorCode ?? "Unexpected";

                if (string.Equals(errorCode, "Validation", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning(
                        "Product image batch update returned VALIDATION failure for {Count} keys — marking as dead-letter and not retrying",
                        keys.Count);

                    await RemovePendingKeysAsync(keys);
                    await RemoveFailedKeysAsync(keys);
                    await PersistDeadLetterKeysAsync(keys);
                    await IncrementAttemptsAsync(keys, ct);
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

        await RemovePendingKeysAsync(keys);

        // Update lifetime attempts and classify keys into those to retry vs dead-letter
        var (toRetry, toDeadLetter) = await IncrementAttemptsAndClassifyAsync(keys, ct);

        if (toDeadLetter.Count > 0)
        {
            await PersistDeadLetterKeysAsync(toDeadLetter);
            await RemoveFailedKeysAsync(toDeadLetter);
        }

        if (toRetry.Count == 0)
            return;

        await PersistFailedKeysAsync(toRetry);

        // Re-enqueue only keys that are still eligible for retry
        try
        {
            // Back off a bit before retrying to avoid hammering the API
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

    public int GetConsecutiveFailures() => _consecutiveFailures;

    private async Task ResetAttemptsAsync(IEnumerable<string> keys)
    {
        try
        {
            await _attemptsFileLock.WaitAsync();
            if (!File.Exists(_attemptsPath))
                return;

            var json = await File.ReadAllTextAsync(_attemptsPath);
            var existing = JsonSerializer.Deserialize<Dictionary<string, int>>(json) ??
                           new Dictionary<string, int>(StringComparer.Ordinal);

            var removeSet = new HashSet<string>(keys, StringComparer.Ordinal);
            foreach (var key in removeSet)
            {
                existing.Remove(key);
            }

            var newJson = JsonSerializer.Serialize(existing);
            await WriteJsonWithRetryAsync(_attemptsPath, newJson);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to reset lifetime attempt counters for product update keys");
        }
        finally
        {
            _attemptsFileLock.Release();
        }
    }

    private async Task<(List<string> ToRetry, List<string> ToDeadLetter)> IncrementAttemptsAndClassifyAsync(
        IEnumerable<string> keys,
        CancellationToken ct)
    {
        var toRetry = new List<string>();
        var toDeadLetter = new List<string>();

        try
        {
            await _attemptsFileLock.WaitAsync(ct);

            Dictionary<string, int> existing;
            if (File.Exists(_attemptsPath))
            {
                var json = await File.ReadAllTextAsync(_attemptsPath, ct);
                existing = JsonSerializer.Deserialize<Dictionary<string, int>>(json) ??
                           new Dictionary<string, int>(StringComparer.Ordinal);
            }
            else
            {
                existing = new Dictionary<string, int>(StringComparer.Ordinal);
            }

            var maxLifetimeAttempts = _options.ProductUpdateMaxLifetimeAttempts > 0
                ? _options.ProductUpdateMaxLifetimeAttempts
                : 20;

            foreach (var key in keys)
            {
                existing.TryGetValue(key, out var attempts);
                attempts++;
                existing[key] = attempts;

                if (attempts >= maxLifetimeAttempts)
                    toDeadLetter.Add(key);
                else
                    toRetry.Add(key);
            }

            var newJson = JsonSerializer.Serialize(existing);
            await WriteJsonWithRetryAsync(_attemptsPath, newJson);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to update product update lifetime attempt counters");
            // On error, conservatively classify all keys as retryable to avoid accidental drops.
            toRetry = keys.ToList();
            toDeadLetter.Clear();
        }
        finally
        {
            _attemptsFileLock.Release();
        }

        return (toRetry, toDeadLetter);
    }

    private async Task IncrementAttemptsAsync(IEnumerable<string> keys, CancellationToken ct)
    {
        _ = await IncrementAttemptsAndClassifyAsync(keys, ct);
    }

    private async Task PersistDeadLetterKeysAsync(IEnumerable<string> keys)
    {
        try
        {
            await _deadLetterFileLock.WaitAsync();

            List<string> existing = [];
            if (File.Exists(_deadLetterKeysPath))
            {
                var json = await File.ReadAllTextAsync(_deadLetterKeysPath);
                existing = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [];
            }

            var set = new HashSet<string>(existing, StringComparer.Ordinal);
            foreach (var key in keys)
                set.Add(key);

            var newJson = JsonSerializer.Serialize(set.ToList(), SharedJsonSerializerContext.Default.ListString);
            await WriteJsonWithRetryAsync(_deadLetterKeysPath, newJson);

            _logger.LogWarning("Persisted {Count} dead-letter product update keys to {Path}", keys.Count(), _deadLetterKeysPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist dead-letter product update keys to disk: {Keys}",
                string.Join(", ", keys));
        }
        finally
        {
            _deadLetterFileLock.Release();
        }
    }

    private async Task RemoveDeadLetterKeysAsync(IEnumerable<string> keys)
    {
        try
        {
            await _deadLetterFileLock.WaitAsync();

            if (!File.Exists(_deadLetterKeysPath))
                return;

            var json = await File.ReadAllTextAsync(_deadLetterKeysPath);
            var existing = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [];

            if (existing.Count == 0)
                return;

            var removeSet = new HashSet<string>(keys, StringComparer.Ordinal);
            var remaining = existing.Where(k => !removeSet.Contains(k)).ToList();

            if (remaining.Count == 0)
            {
                File.Delete(_deadLetterKeysPath);
                _logger.LogDebug("Deleted empty dead-letter product update keys file at {Path}", _deadLetterKeysPath);
            }
            else
            {
                var newJson = JsonSerializer.Serialize(remaining, SharedJsonSerializerContext.Default.ListString);
                await WriteJsonWithRetryAsync(_deadLetterKeysPath, newJson);
                _logger.LogDebug("Updated dead-letter product update keys file at {Path}, remaining keys {Count}", _deadLetterKeysPath, remaining.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove dead-letter product update keys from disk: {Keys}",
                string.Join(", ", keys));
        }
        finally
        {
            _deadLetterFileLock.Release();
        }
    }

    private async Task PersistFailedKeysAsync(List<string> keys)
    {
        try
        {
            await _failedFileLock.WaitAsync();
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
                await WriteJsonWithRetryAsync(_failedKeysPath, newJson);
            }
            finally
            {
                _failedFileLock.Release();
            }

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
            await _pendingFileLock.WaitAsync();
            try
            {
                if (!File.Exists(_pendingKeysPath)) return;

                var json = await File.ReadAllTextAsync(_pendingKeysPath);
                var keys = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString);

                if (keys is not { Count: > 0 })
                    return;

                _logger.LogInformation("Re-enqueueing {Count} pending product update keys", keys.Count);
                foreach (var key in keys)
                {
                    if (alreadyEnqueued.Add(key))
                        _channel.Writer.TryWrite(key);
                }
            }
            finally
            {
                _pendingFileLock.Release();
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
            await _failedFileLock.WaitAsync();
            try
            {
                if (!File.Exists(_failedKeysPath)) return;

                var json = await File.ReadAllTextAsync(_failedKeysPath);
                var keys = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString);

                if (keys is not { Count: > 0 })
                    return;

                _logger.LogInformation("Re-enqueueing {Count} previously failed product update keys", keys.Count);

                // Ensure these are represented in the pending file as well for crash-safety
                await AddPendingKeysAsync(keys);

                foreach (var key in keys)
                {
                    if (alreadyEnqueued.Add(key))
                        _channel.Writer.TryWrite(key);
                }
            }
            finally
            {
                _failedFileLock.Release();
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
            await _pendingFileLock.WaitAsync();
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
                await WriteJsonWithRetryAsync(_pendingKeysPath, newJson);
            }
            finally
            {
                _pendingFileLock.Release();
            }

            _logger.LogDebug("Persisted {Count} pending product update keys to {Path}", keys.Count(), _pendingKeysPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist pending product update keys to disk: {Keys}",
                string.Join(", ", keys));
            throw;
        }
    }

    private async Task RemovePendingKeysAsync(IEnumerable<string> keys)
    {
        try
        {
            await _pendingFileLock.WaitAsync();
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
                    await WriteJsonWithRetryAsync(_pendingKeysPath, newJson);
                    _logger.LogDebug("Updated pending product update keys file at {Path}, remaining keys {Count}", _pendingKeysPath, remaining.Count);
                }
            }
            finally
            {
                _pendingFileLock.Release();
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
            await _failedFileLock.WaitAsync();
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
                    await WriteJsonWithRetryAsync(_failedKeysPath, newJson);
                    _logger.LogDebug("Updated failed product update keys file at {Path}, remaining keys {Count}", _failedKeysPath, remaining.Count);
                }
            }
            finally
            {
                _failedFileLock.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove failed product update keys from disk: {Keys}",
                string.Join(", ", keys));
        }
    }

    private static async Task WriteJsonWithRetryAsync(string path, string json, int maxAttempts = 5, int initialDelayMs = 20)
    {
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                // Explicitly allow concurrent readers while we write these small JSON payloads.
                using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
                using var writer = new StreamWriter(stream);
                await writer.WriteAsync(json);
                await writer.FlushAsync();
                return;
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                // Likely a transient sharing violation; back off briefly and retry.
                await Task.Delay(initialDelayMs * attempt);
            }
        }

        // Final attempt; let any IOException propagate so callers can log appropriately.
        using var finalStream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        using var finalWriter = new StreamWriter(finalStream);
        await finalWriter.WriteAsync(json);
        await finalWriter.FlushAsync();
    }

}
