using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImageDealer.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Services.BackgroundServices;

public sealed class UploadStagingRetryBackgroundService : BackgroundService
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(10);

    private readonly ImageDealerConfiguration _options;
    private readonly ProcessingControllerService _processingController;
    private readonly ILogger<UploadStagingRetryBackgroundService> _logger;
    private int _consecutiveFailures;

    public UploadStagingRetryBackgroundService(
        ImageDealerConfiguration options,
        ProcessingControllerService processingController,
        ILogger<UploadStagingRetryBackgroundService> logger)
    {
        _options = options;
        _processingController = processingController;
        _logger = logger;
    }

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

    public int GetConsecutiveFailures() => _consecutiveFailures;

    private async Task MoveUploadStagingFailedFilesOnceAsync(CancellationToken ct)
    {
        var uploadFailedFolder = string.IsNullOrWhiteSpace(_options.UploadFailedFolder)
            ? _options.FailedFolder
            : _options.UploadFailedFolder;

        var uploadStagingFailedFolder = string.IsNullOrWhiteSpace(_options.UploadStagingFailedFolder)
            ? uploadFailedFolder
            : _options.UploadStagingFailedFolder;

        if (string.IsNullOrWhiteSpace(uploadStagingFailedFolder))
            return;

        var sourcePath = Path.Combine(_options.BasePath, uploadStagingFailedFolder);
        var uploadablePath = Path.Combine(_options.BasePath, _options.UploadableFolder);

        if (!Directory.Exists(sourcePath) || !Directory.Exists(uploadablePath))
            return;

        string[] imageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif" };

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
        }

        await Task.CompletedTask;
    }
}

