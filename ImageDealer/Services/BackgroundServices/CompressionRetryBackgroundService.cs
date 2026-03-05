using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageDealer.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Services.BackgroundServices;

public sealed class CompressionRetryBackgroundService : BackgroundService
{
    private const int MaxRetryAttemptsPerFile = 3;
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(10);

    private readonly ImageDealerConfiguration _options;
    private readonly ProcessingControllerService _processingController;
    private readonly ILogger<CompressionRetryBackgroundService> _logger;

    private readonly string _metadataPath;
    private readonly object _lock = new();
    private Dictionary<string, int> _attempts = new(StringComparer.OrdinalIgnoreCase);
    private int _consecutiveFailures;

    public CompressionRetryBackgroundService(
        ImageDealerConfiguration options,
        ProcessingControllerService processingController,
        ILogger<CompressionRetryBackgroundService> logger)
    {
        _options = options;
        _processingController = processingController;
        _logger = logger;
        _metadataPath = Path.Combine(
            _options.BasePath,
            string.IsNullOrWhiteSpace(_options.CompressionRetryMetadataFileName)
                ? "compression-retries.json"
                : _options.CompressionRetryMetadataFileName);
    }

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

        public int GetConsecutiveFailures() => _consecutiveFailures;

    private async Task RetryFailedCompressionFilesOnceAsync(CancellationToken ct)
    {
        var compressionFailedFolder = string.IsNullOrWhiteSpace(_options.CompressionFailedFolder)
            ? _options.FailedFolder
            : _options.CompressionFailedFolder;

        if (string.IsNullOrWhiteSpace(compressionFailedFolder))
            return;

        var failedPath = Path.Combine(_options.BasePath, compressionFailedFolder);
        var incomingPath = Path.Combine(_options.BasePath, _options.IncomingFolder);

        if (!Directory.Exists(failedPath) || !Directory.Exists(incomingPath))
            return;

        string[] imageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif" };

        var files = new DirectoryInfo(failedPath)
            .GetFiles()
            .Where(f => imageExtensions.Contains(f.Extension.ToLowerInvariant()))
            .OrderBy(f => f.CreationTimeUtc)
            .Take(50) // bound work per scan
            .ToList();

        if (files.Count == 0)
            return;

        int moved = 0;

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();

            int attempts;
            lock (_lock)
            {
                _attempts.TryGetValue(file.Name, out attempts);
            }

            if (attempts >= MaxRetryAttemptsPerFile)
                continue;

            var destinationPath = Path.Combine(incomingPath, file.Name);

            try
            {
                File.Move(file.FullName, destinationPath, overwrite: true);

                lock (_lock)
                {
                    _attempts[file.Name] = attempts + 1;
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
        }
    }

    private async Task LoadMetadataAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(_metadataPath))
                return;

            var json = await File.ReadAllTextAsync(_metadataPath, ct);
            var dict = JsonSerializer.Deserialize<Dictionary<string, int>>(json);
            if (dict is { Count: > 0 })
            {
                lock (_lock)
                {
                    _attempts = new Dictionary<string, int>(dict, StringComparer.OrdinalIgnoreCase);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load compression retry metadata from {Path}", _metadataPath);
        }
    }

    private async Task SaveMetadataAsync(CancellationToken ct)
    {
        Dictionary<string, int> snapshot;
        lock (_lock)
        {
            snapshot = new Dictionary<string, int>(_attempts, StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var json = JsonSerializer.Serialize(snapshot);
            await File.WriteAllTextAsync(_metadataPath, json, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save compression retry metadata to {Path}", _metadataPath);
        }
    }
}

