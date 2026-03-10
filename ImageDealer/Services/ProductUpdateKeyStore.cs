using ImageDealer.Helpers;
using ImageDealer.Models;
using Shared.Serialization;
using System.Text.Json;

namespace ImageDealer.Services;

/// <summary>
/// Handles read/write of pending, failed, dead-letter, and attempt-count JSON files
/// for product update key persistence and crash recovery.
/// </summary>
public interface IProductUpdateKeyStore
{
    /// <summary>
    /// Appends keys to the pending JSON file for crash safety.
    /// </summary>
    Task AddPendingKeysAsync(IEnumerable<string> keys, CancellationToken ct = default);

    /// <summary>
    /// Removes keys from the pending file after successful API update.
    /// </summary>
    Task RemovePendingKeysAsync(IEnumerable<string> keys, CancellationToken ct = default);

    /// <summary>
    /// Loads pending keys from disk.
    /// </summary>
    Task<IReadOnlyList<string>> GetPendingKeysAsync(CancellationToken ct = default);

    /// <summary>
    /// Appends keys to the failed JSON file for retry on next startup.
    /// </summary>
    Task AddFailedKeysAsync(IEnumerable<string> keys, CancellationToken ct = default);

    /// <summary>
    /// Removes keys from the failed file after successful update or dead-letter.
    /// </summary>
    Task RemoveFailedKeysAsync(IEnumerable<string> keys, CancellationToken ct = default);

    /// <summary>
    /// Loads failed keys from disk.
    /// </summary>
    Task<IReadOnlyList<string>> GetFailedKeysAsync(CancellationToken ct = default);

    /// <summary>
    /// Appends keys to the dead-letter JSON file and records timestamps for cooldown.
    /// </summary>
    Task AddDeadLetterKeysAsync(IEnumerable<string> keys, CancellationToken ct = default);

    /// <summary>
    /// Removes keys from the dead-letter file after successful update.
    /// </summary>
    Task RemoveDeadLetterKeysAsync(IEnumerable<string> keys, CancellationToken ct = default);

    /// <summary>
    /// Loads dead-letter keys from disk.
    /// </summary>
    Task<IReadOnlyList<string>> GetDeadLetterKeysAsync(CancellationToken ct = default);

    /// <summary>
    /// Loads dead-letter keys with their added timestamps for cooldown logic.
    /// Keys without timestamps (legacy) get DateTime.MinValue (cooldown expired).
    /// </summary>
    Task<IReadOnlyList<(string Key, DateTime AddedUtc)>> GetDeadLetterKeysWithTimestampsAsync(CancellationToken ct = default);

    /// <summary>
    /// Increments attempt counts for keys and classifies them as retry or dead-letter based on max lifetime attempts.
    /// </summary>
    Task<(List<string> ToRetry, List<string> ToDeadLetter)> IncrementAttemptsAndClassifyAsync(
        IEnumerable<string> keys,
        CancellationToken ct = default);

    /// <summary>
    /// Removes the given keys from the attempts file after successful update.
    /// </summary>
    Task ResetAttemptsAsync(IEnumerable<string> keys, CancellationToken ct = default);
}

/// <summary>
/// Persists product update keys to JSON files (pending, failed, dead-letter, attempts)
/// with file locking and retry on transient IO errors.
/// </summary>
public sealed class ProductUpdateKeyStore : IProductUpdateKeyStore
{
    private readonly ImageDealerConfiguration _options;
    private readonly ILogger<ProductUpdateKeyStore> _logger;
    private readonly string _pendingKeysPath;
    private readonly string _failedKeysPath;
    private readonly string _attemptsPath;
    private readonly string _deadLetterKeysPath;
    private readonly SemaphoreSlim _pendingFileLock = new(1, 1);
    private readonly SemaphoreSlim _failedFileLock = new(1, 1);
    private readonly SemaphoreSlim _attemptsFileLock = new(1, 1);
    private readonly SemaphoreSlim _deadLetterFileLock = new(1, 1);

    /// <summary>Creates the key store with configuration and logger.</summary>
    public ProductUpdateKeyStore(ImageDealerConfiguration options, ILogger<ProductUpdateKeyStore> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _options = options;
        _logger = logger;
        _pendingKeysPath = Path.Combine(options.BasePath, options.PendingProductUpdatesFileName);
        _failedKeysPath = Path.Combine(options.BasePath, options.FailedProductUpdatesFileName);
        _attemptsPath = Path.Combine(options.BasePath, options.ProductUpdateAttemptsFileName);
        _deadLetterKeysPath = Path.Combine(options.BasePath, options.DeadLetterProductUpdatesFileName);
    }

    /// <inheritdoc />
    public async Task AddPendingKeysAsync(IEnumerable<string> keys, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        try
        {
            await _pendingFileLock.WaitAsync(ct);
            try
            {
                var existing = await ReadListAsync(_pendingKeysPath, ct);
                var set = new HashSet<string>(existing, StringComparer.Ordinal);
                foreach (var key in keys)
                    set.Add(key);
                await WriteListAsync(_pendingKeysPath, set.ToList(), ct);
            }
            finally
            {
                _pendingFileLock.Release();
            }
            _logger.LogDebug("Persisted {Count} pending product update keys to {Path}", keys.Count(), _pendingKeysPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist pending product update keys to disk: {Keys}", string.Join(", ", keys));
            throw;
        }
    }

    /// <inheritdoc />
    public async Task RemovePendingKeysAsync(IEnumerable<string> keys, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        try
        {
            await _pendingFileLock.WaitAsync(ct);
            try
            {
                await RemoveKeysFromListAsync(_pendingKeysPath, keys, ct);
            }
            finally
            {
                _pendingFileLock.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove pending product update keys from disk: {Keys}", string.Join(", ", keys));
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetPendingKeysAsync(CancellationToken ct = default)
    {
        await _pendingFileLock.WaitAsync(ct);
        try
        {
            return await ReadListAsync(_pendingKeysPath, ct);
        }
        finally
        {
            _pendingFileLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task AddFailedKeysAsync(IEnumerable<string> keys, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        try
        {
            await _failedFileLock.WaitAsync(ct);
            try
            {
                var existing = await ReadListAsync(_failedKeysPath, ct);
                var set = new HashSet<string>(existing, StringComparer.Ordinal);
                foreach (var key in keys)
                    set.Add(key);
                await WriteListAsync(_failedKeysPath, set.ToList(), ct);
            }
            finally
            {
                _failedFileLock.Release();
            }
            _logger.LogWarning("Persisted {Count} failed product update keys to {Path}", keys.Count(), _failedKeysPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist {Count} failed product update keys to disk: {Keys}",
                keys.Count(), string.Join(", ", keys));
        }
    }

    /// <inheritdoc />
    public async Task RemoveFailedKeysAsync(IEnumerable<string> keys, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        try
        {
            await _failedFileLock.WaitAsync(ct);
            try
            {
                await RemoveKeysFromListAsync(_failedKeysPath, keys, ct);
            }
            finally
            {
                _failedFileLock.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove failed product update keys from disk: {Keys}", string.Join(", ", keys));
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetFailedKeysAsync(CancellationToken ct = default)
    {
        await _failedFileLock.WaitAsync(ct);
        try
        {
            return await ReadListAsync(_failedKeysPath, ct);
        }
        finally
        {
            _failedFileLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task AddDeadLetterKeysAsync(IEnumerable<string> keys, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        try
        {
            var keysList = keys.ToList();
            var now = DateTime.UtcNow.ToString("o");

            await _deadLetterFileLock.WaitAsync(ct);
            try
            {
                var existing = await ReadDeadLetterDictAsync(ct);
                foreach (var key in keysList)
                    existing[key] = now;
                await WriteDeadLetterDictAsync(existing, ct);
            }
            finally
            {
                _deadLetterFileLock.Release();
            }

            _logger.LogWarning("Persisted {Count} dead-letter product update keys to {Path}", keysList.Count, _deadLetterKeysPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist dead-letter product update keys to disk: {Keys}", string.Join(", ", keys));
        }
    }

    /// <inheritdoc />
    public async Task RemoveDeadLetterKeysAsync(IEnumerable<string> keys, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        try
        {
            await _deadLetterFileLock.WaitAsync(ct);
            try
            {
                var existing = await ReadDeadLetterDictAsync(ct);
                var removeSet = new HashSet<string>(keys, StringComparer.Ordinal);
                foreach (var key in removeSet)
                    existing.Remove(key);
                await WriteDeadLetterDictAsync(existing, ct);
            }
            finally
            {
                _deadLetterFileLock.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove dead-letter product update keys from disk: {Keys}", string.Join(", ", keys));
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetDeadLetterKeysAsync(CancellationToken ct = default)
    {
        await _deadLetterFileLock.WaitAsync(ct);
        try
        {
            var dict = await ReadDeadLetterDictAsync(ct);
            return dict.Keys.ToList();
        }
        finally
        {
            _deadLetterFileLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Key, DateTime AddedUtc)>> GetDeadLetterKeysWithTimestampsAsync(CancellationToken ct = default)
    {
        await _deadLetterFileLock.WaitAsync(ct);
        try
        {
            var dict = await ReadDeadLetterDictAsync(ct);
            var result = new List<(string Key, DateTime AddedUtc)>(dict.Count);
            foreach (var (key, value) in dict)
            {
                var addedUtc = DateTime.MinValue;
                if (!string.IsNullOrEmpty(value) &&
                    DateTime.TryParse(value, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
                {
                    addedUtc = dt;
                }
                result.Add((key, addedUtc));
            }
            return result;
        }
        finally
        {
            _deadLetterFileLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<(List<string> ToRetry, List<string> ToDeadLetter)> IncrementAttemptsAndClassifyAsync(
        IEnumerable<string> keys,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var toRetry = new List<string>();
        var toDeadLetter = new List<string>();

        try
        {
            await _attemptsFileLock.WaitAsync(ct);

            var existing = await JsonFileHelper.TryReadJsonAsync(
                _attemptsPath,
                json => JsonSerializer.Deserialize<Dictionary<string, int>>(json) ?? new Dictionary<string, int>(StringComparer.Ordinal),
                () => new Dictionary<string, int>(StringComparer.Ordinal),
                _logger,
                ct);

            var maxLifetimeAttempts = _options.ProductUpdateMaxLifetimeAttempts > 0
                ? _options.ProductUpdateMaxLifetimeAttempts
                : 20;

            // Classify each key: retry if under maxLifetimeAttempts, else dead-letter for cooldown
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
            await WriteJsonWithRetryAsync(_attemptsPath, newJson, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to update product update lifetime attempt counters");
            toRetry = keys.ToList();
            toDeadLetter.Clear();
        }
        finally
        {
            _attemptsFileLock.Release();
        }

        return (toRetry, toDeadLetter);
    }

    /// <inheritdoc />
    public async Task ResetAttemptsAsync(IEnumerable<string> keys, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        try
        {
            await _attemptsFileLock.WaitAsync(ct);
            var existing = await JsonFileHelper.TryReadJsonAsync(
                _attemptsPath,
                json => JsonSerializer.Deserialize<Dictionary<string, int>>(json) ?? new Dictionary<string, int>(StringComparer.Ordinal),
                () => new Dictionary<string, int>(StringComparer.Ordinal),
                _logger,
                ct);

            if (existing.Count == 0)
                return;

            var removeSet = new HashSet<string>(keys, StringComparer.Ordinal);
            foreach (var key in removeSet)
            {
                existing.Remove(key);
            }

            var newJson = JsonSerializer.Serialize(existing);
            await WriteJsonWithRetryAsync(_attemptsPath, newJson, ct);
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

    private async Task<List<string>> ReadListAsync(string path, CancellationToken ct)
    {
        return await JsonFileHelper.TryReadJsonAsync(
            path,
            json => JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [],
            () => [],
            _logger,
            ct,
            repairWithContent: "[]");
    }

    private async Task WriteListAsync(string path, List<string> list, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(list, SharedJsonSerializerContext.Default.ListString);
        await WriteJsonWithRetryAsync(path, json, ct);
    }

    /// <summary>
    /// Reads dead-letter file. Supports both legacy list format ["key1","key2"] and dict format {"key1":"2025-03-06T10:00:00Z"}.
    /// Legacy entries get DateTime.MinValue for cooldown (considered expired).
    /// </summary>
    private async Task<Dictionary<string, string>> ReadDeadLetterDictAsync(CancellationToken ct)
    {
        return await JsonFileHelper.TryReadJsonAsync(
            _deadLetterKeysPath,
            json =>
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.ValueKind == JsonValueKind.Object)
                {
                    var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var prop in root.EnumerateObject())
                        dict[prop.Name] = prop.Value.GetString() ?? string.Empty;
                    return dict;
                }

                if (root.ValueKind == JsonValueKind.Array)
                {
                    var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var elem in root.EnumerateArray())
                    {
                        var key = elem.GetString();
                        if (!string.IsNullOrEmpty(key))
                            dict[key] = string.Empty;
                    }
                    return dict;
                }

                return new Dictionary<string, string>(StringComparer.Ordinal);
            },
            () => new Dictionary<string, string>(StringComparer.Ordinal),
            _logger,
            ct,
            repairWithContent: "{}");
    }

    private async Task WriteDeadLetterDictAsync(Dictionary<string, string> dict, CancellationToken ct)
    {
        if (dict.Count == 0)
        {
            if (File.Exists(_deadLetterKeysPath))
                File.Delete(_deadLetterKeysPath);
            _logger.LogDebug("Deleted empty dead-letter file at {Path}", _deadLetterKeysPath);
            return;
        }
        var json = JsonSerializer.Serialize(dict);
        await WriteJsonWithRetryAsync(_deadLetterKeysPath, json, ct);
    }

    private async Task RemoveKeysFromListAsync(string path, IEnumerable<string> keysToRemove, CancellationToken ct)
    {
        var existing = await JsonFileHelper.TryReadJsonAsync(
            path,
            json => JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [],
            () => new List<string>(),
            _logger,
            ct);

        if (existing.Count == 0)
            return;

        var removeSet = new HashSet<string>(keysToRemove, StringComparer.Ordinal);
        var remaining = existing.Where(k => !removeSet.Contains(k)).ToList();

        if (remaining.Count == 0)
        {
            File.Delete(path);
            _logger.LogDebug("Deleted empty file at {Path}", path);
        }
        else
        {
            var newJson = JsonSerializer.Serialize(remaining, SharedJsonSerializerContext.Default.ListString);
            await WriteJsonWithRetryAsync(path, newJson, ct);
            _logger.LogDebug("Updated file at {Path}, remaining keys {Count}", path, remaining.Count);
        }
    }

    /// <summary>Writes JSON with retry on transient IOException (e.g. file locked); uses exponential backoff between attempts.</summary>
    private static async Task WriteJsonWithRetryAsync(string path, string json, CancellationToken ct, int maxAttempts = 5, int initialDelayMs = 20)
    {
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await JsonFileHelper.WriteJsonAtomicAsync(path, json, ct);
                return;
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                await Task.Delay(initialDelayMs * attempt, ct);
            }
        }

        await JsonFileHelper.WriteJsonAtomicAsync(path, json, ct);
    }
}
