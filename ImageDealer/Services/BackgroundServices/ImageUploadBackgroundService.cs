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
    /// Watches the uploadable folder, uploads batches to S3 and enqueues product
    /// updates; respects auto-processing and network health.
    /// </summary>
    public class ImageUploadBackgroundService : BackgroundService
    {
        private readonly IHostApplicationLifetime _lifetime;
        private readonly ILogger<ImageUploadBackgroundService> _logger;
        private readonly IFileProcessorService _fileProcessor;
        private readonly ImageDealerConfiguration _options;
        private readonly IProcessingController _processingController;
        private readonly IStatusUpdateNotifier _statusNotifier;
        private readonly INetworkHealthService _networkHealth;
        private readonly SemaphoreSlim _signal = new(0, 1);
        private IFolderWatcher? _folderWatcher;

        /// <summary>Creates the upload background service with file processor and configuration.</summary>
        public ImageUploadBackgroundService(
            ILogger<ImageUploadBackgroundService> logger,
            IFileProcessorService fileProcessor,
            ImageDealerConfiguration options,
            IProcessingController processingController,
            IHostApplicationLifetime lifetime,
            IStatusUpdateNotifier statusNotifier,
            INetworkHealthService networkHealth)
        {
            _logger = logger;
            _fileProcessor = fileProcessor;
            _options = options;
            _processingController = processingController;
            _lifetime = lifetime;
            _statusNotifier = statusNotifier;
            _networkHealth = networkHealth;
        }

        /// <summary>
        /// Runs the main loop: waits for auto-enabled and network online, then uploads batches until auto is disabled or stopped.
        /// </summary>
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("ImageUploader background service starting");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _processingController.WaitForAutoEnabledAsync(stoppingToken);
                    await RunUploadLoopAsync(stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in ImageUploader Background Service");
                }
            }

            _logger.LogInformation("ImageUploader background service stopping");
        }

        /// <summary>
        /// Runs the upload loop: waits for file events or timeout, polls batches, and uploads to S3 until auto is disabled.
        /// </summary>
        private async Task RunUploadLoopAsync(CancellationToken stoppingToken)
        {
            var signalTask = _signal.WaitAsync(stoppingToken);
            _signal.Release();

            while (!stoppingToken.IsCancellationRequested && _processingController.IsAutoEnabled)
            {
                _statusNotifier.RequestStatusUpdateIfNeeded();

                if (!_networkHealth.IsApiReachable)
                {
                    _logger.LogWarning("Network is offline — pausing uploads until connectivity is restored");
                    try
                    {
                        await _networkHealth.WaitForOnlineAsync(stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }

                    continue;
                }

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

                var nextBatch = _fileProcessor.GetNextBatch(_options.UploadBatchSize, _options.UploadableFolder);
                while (nextBatch.Any() && _processingController.IsAutoEnabled && !stoppingToken.IsCancellationRequested)
                {
                    if (!_networkHealth.IsApiReachable)
                    {
                        _logger.LogWarning("Network went offline during upload loop — breaking current batch processing");
                        break;
                    }

                    await _fileProcessor.UploadBatchAsync(nextBatch, stoppingToken);
                    _statusNotifier.RequestStatusUpdate();

                    nextBatch = _fileProcessor.GetNextBatch(_options.UploadBatchSize, _options.UploadableFolder);
                }
            }

            _statusNotifier.RequestStatusUpdateIfNeeded();
        }

        /// <summary>Creates and starts the FolderWatcherService on the uploadable folder; subscribes to FilesArrived to signal the upload loop.</summary>
        private void StartWatcher()
        {
            var watchPath = Path.Combine(_options.BasePath, _options.UploadableFolder);
            _folderWatcher = new FolderWatcherService(
                _logger,
                watchPath,
                NotifyFilters.FileName,
                subscribeToChanged: false);
            _folderWatcher.FilesArrived += (_, _) => Signal();
            _folderWatcher.Start();
        }

        /// <summary>
        /// Releases the semaphore to wake the upload loop; ignores SemaphoreFullException.
        /// </summary>
        private void Signal()
        {
            try
            {
                _signal.Release();
            }
            catch (SemaphoreFullException ex)
            {
                _logger.LogWarning(ex, "SemaphoreFullException on Release — upload loop already signaled");
            }
        }

        /// <summary>Starts the uploadable folder watcher before running the upload loop.</summary>
        public override Task StartAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("ImageUploader service is starting");

            try
            {
                StartWatcher();
            }
            catch (Exception ex)
            {
                _logger.LogCritical(ex, "Failed to initialize uploader service");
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
            _logger.LogInformation("ImageUploader service is stopping");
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