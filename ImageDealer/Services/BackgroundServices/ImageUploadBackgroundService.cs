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
    public class ImageUploadBackgroundService : BackgroundService
    {
        private readonly IHostApplicationLifetime _lifetime;
        private readonly ILogger<ImageUploadBackgroundService> _logger;
        private readonly IFileProcessorService _fileProcessor;
        private readonly ImageDealerConfiguration _options;
        private readonly ProcessingControllerService _processingController;
        private readonly StatusUpdateNotifier _statusNotifier;
        private readonly INetworkHealthService _networkHealth;
        private readonly SemaphoreSlim _signal = new(0, 1);
        private FileSystemWatcher? _watcher;

        public ImageUploadBackgroundService(
            ILogger<ImageUploadBackgroundService> logger,
            IFileProcessorService fileProcessor,
            ImageDealerConfiguration options,
            ProcessingControllerService processingController,
            IHostApplicationLifetime lifetime,
            StatusUpdateNotifier statusNotifier,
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

        private async Task RunUploadLoopAsync(CancellationToken stoppingToken)
        {
            var signalTask = _signal.WaitAsync(stoppingToken);
            _signal.Release();

            while (!stoppingToken.IsCancellationRequested && _processingController.IsAutoEnabled)
            {
                _statusNotifier.RequestStatusUpdateIfNeeded();

                if (!_networkHealth.IsOnline)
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
                    if (!_networkHealth.IsOnline)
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

        private void StartWatcher()
        {
            var watchPath = Path.Combine(_options.BasePath, _options.UploadableFolder);
            _watcher = new FileSystemWatcher(watchPath)
            {
                EnableRaisingEvents = true,
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName,
                InternalBufferSize = 64 * 1024
            };

            _watcher.Created += OnFileEvent;

            _watcher.Error += (_, e) =>
            {
                _logger.LogError(e.GetException(), "FileSystemWatcher error — attempting restart");
                try
                {
                    _watcher!.EnableRaisingEvents = false;
                    _watcher!.EnableRaisingEvents = true;
                    _logger.LogInformation("FileSystemWatcher restarted successfully");
                }
                catch (Exception ex)
                {
                    _logger.LogCritical(ex, "FileSystemWatcher restart failed — falling back to 5-minute polling");
                }

                Signal();
            };
        }

        private void OnFileEvent(object sender, FileSystemEventArgs e) => Signal();

        private void Signal()
        {
            try
            {
                _signal.Release();
            }
            catch (SemaphoreFullException)
            {
                // Already signaled — a pending check is queued, nothing to do
            }
        }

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

        public override Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("ImageUploader service is stopping");
            return base.StopAsync(cancellationToken);
        }

        public override void Dispose()
        {
            _watcher?.Dispose();
            _signal.Dispose();
            base.Dispose();
        }
    }
}