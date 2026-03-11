using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageDealer.Helpers;
using ImageDealer.Models;
using ImageDealer.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Services.BackgroundServices;

/// <summary>
/// Periodically moves files from the compression-failed folder back to incoming
/// for another compression attempt, with per-file attempt limits and persisted metadata.
/// </summary>
public sealed class CompressionRetryBackgroundService : BackgroundService
{
    private const int MaxRetryAttemptsPerFile = 3;
    private const int MaxFilesPerScan = 50;
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(10);

    private readonly ImageDealerConfiguration _options;
    private readonly IProcessingController _processingController;
    private readonly IStatusUpdateNotifier _statusNotifier;
    private readonly ILogger<CompressionRetryBackgroundService> _logger;

    private readonly string _metadataPath;
    private readonly object _lock = new();
    private Dictionary<string, RetryEntry> _attempts = new(StringComparer.OrdinalIgnoreCase);
    private int _consecutiveFailures;

    /// <summary>Creates the retry service with configuration and dependencies.</summary>
    public CompressionRetryBackgroundService(
        ImageDealerConfiguration options,
        IProcessingController processingController,
        IStatusUpdateNotifier statusNotifier,
        ILogger<CompressionRetryBackgroundService> logger)
    {
        _options = options;
        _processingController = processingController;
        _statusNotifier = statusNotifier;
        _logger = logger;
        _metadataPath = Path.Combine(
            _options.BasePath,
            string.IsNullOrWhiteSpace(_options.CompressionRetryMetadataFileName)
                ? "compression-retries.json"
                : _options.CompressionRetryMetadataFileName);
    }

    /// <summary>
    /// Runs the main loop: periodically scans compression-failed and moves eligible files back to incoming when auto is enabled.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("CompressionRetryBackgroundService starting");

        await LoadMetadataAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_processingController.IsAutoEnabled)
                {
                    await RetryFailedCompressionFilesOnceAsync(stoppingToken);
                }

                _consecutiveFailures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in CompressionRetryBackgroundService loop");
                _consecutiveFailures++;

                var escalationThreshold = _options.MaxConsecutiveFailuresBeforeEscalation > 0
                    ? _options.MaxConsecutiveFailuresBeforeEscalation
                    : 10;

                if (_consecutiveFailures == escalationThreshold)
                {
                    _logger.LogCritical(
                        "CompressionRetryBackgroundService encountered {Count} consecutive failures — service may be degraded",
                        _consecutiveFailures);
                }
            }

            try
            {
                await Task.Delay(ScanInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _logger.LogInformation("CompressionRetryBackgroundService stopping");
    }

    /// <summary>
    /// Returns the number of consecutive failures in the retry loop; used for status reporting.
    /// </summary>
    public int GetConsecutiveFailures() => _consecutiveFailures;

    /// <summary>
    /// Scans the compression-failed folder and moves files back to incoming for retry, respecting per-file attempt limits.
    /// </summary>
    private async Task RetryFailedCompressionFilesOnceAsync(CancellationToken ct)
    {
        var compressionFailedFolder = _options.CompressionFailedFolder;

        if (string.IsNullOrWhiteSpace(compressionFailedFolder))
            return;

        var failedPath = Path.Combine(_options.BasePath, compressionFailedFolder);
        var incomingPath = Path.Combine(_options.BasePath, _options.IncomingFolder);

        if (!Directory.Exists(failedPath) || !Directory.Exists(incomingPath))
            return;

        var imageExtensions = ImageDealerConstants.SupportedImageExtensions;

        var files = new DirectoryInfo(failedPath)
            .GetFiles("*.*", SearchOption.AllDirectories)
            .Where(f => imageExtensions.Contains(f.Extension.ToLowerInvariant()))
            .OrderBy(f => f.CreationTimeUtc)
            .Take(MaxFilesPerScan)
            .ToList();

        if (files.Count == 0)
            return;

        int moved = 0;

        var cooldownSeconds = _options.CompressionRetryCooldownSeconds > 0
            ? _options.CompressionRetryCooldownSeconds
            : 3600;
        var cooldown = TimeSpan.FromSeconds(cooldownSeconds);
        var now = DateTime.UtcNow;

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();

            // Skip files with unparseable filenames (e.g. old format) - retrying will never succeed
            if (NewImageFilenameParser.TryParse(file.Name) is null)
                continue;

            RetryEntry? entry = null;
            lock (_lock)
            {
                if (_attempts.TryGetValue(file.Name, out var e))
                    entry = e;
            }

            var attempts = entry?.Attempts ?? 0;
            var lastRetryUtc = entry?.LastRetryUtc ?? DateTime.MinValue;

            if (attempts >= MaxRetryAttemptsPerFile)
            {
                if (now - lastRetryUtc < cooldown)
                    continue;
                attempts = 0;
                lastRetryUtc = DateTime.MinValue;
            }

            var destinationPath = Path.Combine(incomingPath, file.Name);

            try
            {
                File.Move(file.FullName, destinationPath, overwrite: true);

                lock (_lock)
                {
                    _attempts[file.Name] = new RetryEntry(attempts + 1, now);
                }

                moved++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to move compression-failed file {File} back to incoming for retry",
                    file.Name);
            }
        }

        if (moved > 0)
        {
            _logger.LogInformation(
                "Moved {Count} compression-failed files back to incoming for retry",
                moved);
            await SaveMetadataAsync(ct);
            _statusNotifier.RequestStatusUpdateIfNeeded();
        }
    }

    private async Task LoadMetadataAsync(CancellationToken ct)
    {
        try
        {
            var parsed = await JsonFileHelper.TryReadJsonAsync(
                _metadataPath,
                json =>
                {
                    var raw = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
                    if (raw is not { Count: > 0 })
                        return new Dictionary<string, RetryEntry>(StringComparer.OrdinalIgnoreCase);

                    var result = new Dictionary<string, RetryEntry>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kvp in raw)
                    {
                        var el = kvp.Value;
                        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var legacyAttempts))
                        {
                            result[kvp.Key] = new RetryEntry(legacyAttempts, DateTime.MinValue);
                        }
                        else if (el.ValueKind == JsonValueKind.Object)
                        {
                            var attempts = el.TryGetProperty("attempts", out var a) ? a.GetInt32() : 0;
                            var utc = DateTime.MinValue;
                            if (el.TryGetProperty("lastRetryUtc", out var u))
                            {
                                var s = u.GetString();
                                if (!string.IsNullOrEmpty(s) && DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
                                    utc = dt;
                            }
                            result[kvp.Key] = new RetryEntry(attempts, utc);
                        }
                    }
                    return result;
                },
                () => new Dictionary<string, RetryEntry>(StringComparer.OrdinalIgnoreCase),
                _logger,
                ct);

            if (parsed.Count > 0)
            {
                lock (_lock)
                {
                    _attempts = parsed;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load compression retry metadata from {Path}", _metadataPath);
        }
    }

    /// <summary>
    /// Persists per-file retry attempt counts and timestamps to the JSON file.
    /// </summary>
    private async Task SaveMetadataAsync(CancellationToken ct)
    {
        Dictionary<string, RetryEntry> snapshot;
        lock (_lock)
        {
            snapshot = new Dictionary<string, RetryEntry>(_attempts, StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var options = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false
            };
            var json = JsonSerializer.Serialize(snapshot, options);
            await JsonFileHelper.WriteJsonAtomicAsync(_metadataPath, json, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save compression retry metadata to {Path}", _metadataPath);
        }
    }
}

