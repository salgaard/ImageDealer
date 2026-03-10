using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImageDealer.Models;
using ImageDealer.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Services.BackgroundServices;

/// <summary>
/// Periodically retries staging failures: moves files from the upload-staging-failed folder
/// back to uploadable so they can be retried. Handles failures that occurred when moving
/// files into the upload folder (e.g. compressed → uploadable), not S3 upload failures.
/// Runs only when UploadStagingFailedFolder is configured (non-empty) and auto-processing is enabled.
/// When UploadStagingFailedFolder is empty, staging failures go to upload_failed and
/// UploadRetryBackgroundService handles them along with S3 upload failures.
/// </summary>
public sealed class UploadStagingRetryBackgroundService : BackgroundService
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(10);

    private readonly ImageDealerConfiguration _options;
    private readonly IProcessingController _processingController;
    private readonly IStatusUpdateNotifier _statusNotifier;
    private readonly ILogger<UploadStagingRetryBackgroundService> _logger;
    private int _consecutiveFailures;

    /// <summary>Creates the retry service with configuration and dependencies.</summary>
    public UploadStagingRetryBackgroundService(
        ImageDealerConfiguration options,
        IProcessingController processingController,
        IStatusUpdateNotifier statusNotifier,
        ILogger<UploadStagingRetryBackgroundService> logger)
    {
        _options = options;
        _processingController = processingController;
        _statusNotifier = statusNotifier;
        _logger = logger;
    }

    /// <summary>
    /// Runs the main loop: periodically moves upload-staging-failed files back to uploadable when auto is enabled.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("UploadStagingRetryBackgroundService starting");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_processingController.IsAutoEnabled)
                {
                    await MoveUploadStagingFailedFilesOnceAsync(stoppingToken);
                }

                _consecutiveFailures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in UploadStagingRetryBackgroundService loop");
                _consecutiveFailures++;

                var escalationThreshold = _options.MaxConsecutiveFailuresBeforeEscalation > 0
                    ? _options.MaxConsecutiveFailuresBeforeEscalation
                    : 10;

                if (_consecutiveFailures == escalationThreshold)
                {
                    _logger.LogCritical(
                        "UploadStagingRetryBackgroundService encountered {Count} consecutive failures — service may be degraded",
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

        _logger.LogInformation("UploadStagingRetryBackgroundService stopping");
    }

    /// <summary>
    /// Returns the number of consecutive failures in the retry loop; used for status reporting.
    /// </summary>
    public int GetConsecutiveFailures() => _consecutiveFailures;

    /// <summary>
    /// Scans the upload-staging-failed folder and moves image files back to uploadable for retry.
    /// Skips when UploadStagingFailedFolder is empty (UploadRetryBackgroundService handles upload_failed in that case).
    /// </summary>
    private async Task MoveUploadStagingFailedFilesOnceAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.UploadStagingFailedFolder))
            return;

        var sourcePath = Path.Combine(_options.BasePath, _options.UploadStagingFailedFolder);
        var uploadablePath = Path.Combine(_options.BasePath, _options.UploadableFolder);

        if (!Directory.Exists(sourcePath) || !Directory.Exists(uploadablePath))
            return;

        var imageExtensions = ImageDealerConstants.SupportedImageExtensions;

        var files = new DirectoryInfo(sourcePath)
            .GetFiles()
            .Where(f => imageExtensions.Contains(f.Extension.ToLowerInvariant()))
            .OrderBy(f => f.CreationTimeUtc)
            .Take(50)
            .ToList();

        if (files.Count == 0)
            return;

        int moved = 0;

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();

            var destinationPath = Path.Combine(uploadablePath, file.Name);

            try
            {
                File.Move(file.FullName, destinationPath, overwrite: true);
                moved++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to move upload-staging-failed file {File} back to uploadable for retry",
                    file.Name);
            }
        }

        if (moved > 0)
        {
            _logger.LogInformation(
                "Moved {Count} upload-staging-failed files back to uploadable for retry",
                moved);
            _statusNotifier.RequestStatusUpdateIfNeeded();
        }

        await Task.CompletedTask;
    }
}

