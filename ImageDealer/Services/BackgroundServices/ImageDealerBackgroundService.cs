using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImageDealer.Models;
using ImageDealer.Services.BackgroundServices;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Services
{
    /// <summary>
    /// Watches the incoming folder (FileSystemWatcher + polling), pulls batches
    /// into processing, and drives compression and move-to-uploadable via the file processor.
    /// </summary>
    public class ImageDealerBackgroundService : BackgroundService
    {
        private readonly IHostApplicationLifetime _lifetime;
        private readonly ILogger<ImageDealerBackgroundService> _logger;
        private readonly IFileProcessorService _fileProcessor;
        private readonly ImageDealerConfiguration _options;
        private readonly IProcessingController _processingController;
        private readonly IStatusUpdateNotifier _statusNotifier;
        private readonly SemaphoreSlim _signal = new(0, 1);
        private IFolderWatcher? _folderWatcher;

        /// <summary>Creates the background service with file processor and configuration.</summary>
        public ImageDealerBackgroundService(
            ILogger<ImageDealerBackgroundService> logger,
            IFileProcessorService fileProcessor,
            ImageDealerConfiguration options,
            IProcessingController processingController,
            IHostApplicationLifetime lifetime,
            IStatusUpdateNotifier statusNotifier)
        {
            _logger = logger;
            _fileProcessor = fileProcessor;
            _options = options;
            _processingController = processingController;
            _lifetime = lifetime;
            _statusNotifier = statusNotifier;
        }

        /// <summary>
        /// Runs the main loop: waits for auto-enabled, then processes compression batches until auto is disabled or stopped.
        /// </summary>
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("ImageDealer background service starting");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _processingController.WaitForAutoEnabledAsync(stoppingToken);
                    await RunProcessingLoopAsync(stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in Image Background Service");
                }
            }

            _logger.LogInformation("ImageDealer background service stopping");
        }

        /// <summary>
        /// Runs the compression loop: waits for file events or timeout, polls batches, and compresses until auto is disabled.
        /// </summary>
        private async Task RunProcessingLoopAsync(CancellationToken stoppingToken)
        {
            var signalTask = _signal.WaitAsync(stoppingToken);
            _signal.Release();

            while (!stoppingToken.IsCancellationRequested && _processingController.IsAutoEnabled)
            {
                _statusNotifier.RequestStatusUpdateIfNeeded();

                using var iterCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                try
                {
                    await Task.WhenAny(
                        signalTask,
                        Task.Delay(TimeSpan.FromMinutes(5), iterCts.Token),
                        _processingController.WaitForAutoDisabledAsync(iterCts.Token)
                    );
                }
                finally
                {
                    iterCts.Cancel();
                }

                if (!_processingController.IsAutoEnabled) break;

                if (signalTask.IsCompleted)
                    signalTask = _signal.WaitAsync(stoppingToken);

                var nextBatch = _fileProcessor.GetNextBatch(_options.CompressionBatchSize, _options.IncomingFolder);
                while (nextBatch.Any() && _processingController.IsAutoEnabled && !stoppingToken.IsCancellationRequested)
                {
                    await _fileProcessor.CompressBatchAsync(nextBatch, stoppingToken);
                    _statusNotifier.RequestStatusUpdate();

                    if (_options.CompressionBatchDelayMs > 0)
                        await Task.Delay(_options.CompressionBatchDelayMs, stoppingToken);

                    nextBatch = _fileProcessor.GetNextBatch(_options.CompressionBatchSize, _options.IncomingFolder);
                }
            }

            _statusNotifier.RequestStatusUpdateIfNeeded();
        }

        /// <summary>Creates and starts the FolderWatcherService on the incoming folder; subscribes to FilesArrived to signal the processing loop.</summary>
        private void StartWatcher()
        {
            var watchPath = Path.Combine(_options.BasePath, _options.IncomingFolder);
            _folderWatcher = new FolderWatcherService(
                _logger,
                watchPath,
                NotifyFilters.FileName | NotifyFilters.LastWrite,
                subscribeToChanged: true);
            _folderWatcher.FilesArrived += (_, _) => Signal();
            _folderWatcher.Start();
        }

        /// <summary>Releases the semaphore to wake the processing loop; ignores SemaphoreFullException when already signaled.</summary>
        private void Signal()
        {
            try
            {
                _signal.Release();
            }
            catch (SemaphoreFullException ex)
            {
                _logger.LogWarning(ex, "SemaphoreFullException on Release — processing loop already signaled");
            }
        }

        /// <summary>Starts the file watcher before running the processing loop.</summary>
        public override Task StartAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("ImageDealer service is starting");

            try
            {
                StartWatcher();
            }
            catch (Exception ex)
            {
                _logger.LogCritical(ex, "Failed to initialize service");
                _lifetime.StopApplication();
                throw;
            }

            return base.StartAsync(cancellationToken);
        }

        /// <summary>
        /// Logs the stop and delegates to base.
        /// </summary>
        public override Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("ImageDealer service is stopping");
            return base.StopAsync(cancellationToken);
        }

        /// <summary>
        /// Disposes the folder watcher and semaphore.
        /// </summary>
        public override void Dispose()
        {
            _folderWatcher?.Dispose();
            _signal.Dispose();
            base.Dispose();
        }
    }
}