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
        private readonly SemaphoreSlim _signal = new(0, 1);
        private FileSystemWatcher? _watcher;

        public ImageUploadBackgroundService(
            ILogger<ImageUploadBackgroundService> logger,
            IFileProcessorService fileProcessor,
            ImageDealerConfiguration options,
            ProcessingControllerService processingController,
            IHostApplicationLifetime lifetime,
            StatusUpdateNotifier statusNotifier)
        {
            _logger = logger;
            _fileProcessor = fileProcessor;
            _options = options;
            _processingController = processingController;
            _lifetime = lifetime;
            _statusNotifier = statusNotifier;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("ImageUploader background service starting");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // Block here until auto is enabled (returns immediately if already enabled)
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

            _signal.Release(); // Trigger an initial check immediately on start

            while (!stoppingToken.IsCancellationRequested && _processingController.IsAutoEnabled)
            {
                await Task.WhenAny(
                    signalTask,
                    Task.Delay(TimeSpan.FromMinutes(5), stoppingToken),
                    _processingController.WaitForAutoDisabledAsync(stoppingToken)
                );

                if (!_processingController.IsAutoEnabled) break;

                if (signalTask.IsCompleted)
                    signalTask = _signal.WaitAsync(stoppingToken);

                _statusNotifier.RequestStatusUpdate();

                var nextBatch = _fileProcessor.GetNextBatch(_options.BatchSize, _options.UploadableFolder);
                while (nextBatch.Any() && _processingController.IsAutoEnabled && !stoppingToken.IsCancellationRequested)
                {
                    await _fileProcessor.UploadBatchForTestingAsync(nextBatch, stoppingToken);
                    _statusNotifier.RequestStatusUpdate();
                    await Task.Delay(500, stoppingToken);
                    nextBatch = _fileProcessor.GetNextBatch(_options.BatchSize, _options.UploadableFolder);
                }
            }

            _statusNotifier.RequestStatusUpdate();
        }


        private void StartWatcher()
        {
            var watchPath = Path.Combine(_options.BasePath, _options.UploadableFolder);
            _watcher = new FileSystemWatcher(watchPath)
            {
                EnableRaisingEvents = true,
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024
            };

            _watcher.Created += OnFileEvent;
            _watcher.Changed += OnFileEvent;

            _watcher.Error += (_, e) =>
            {
                _logger.LogError(e.GetException(), "FileSystemWatcher error");
                Signal();
            };
        }

        private void OnFileEvent(object sender, FileSystemEventArgs e)
        {
            Signal();
        }

        private void Signal()
        {
            try
            {
                _signal.Release();
            }
            catch (SemaphoreFullException)
            {
                // Already signaled
            }
        }

        public override Task StartAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Service is starting");

            try
            {
                _fileProcessor.InitializeFolders();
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

        public override Task StopAsync(CancellationToken cancellationToken)
        {
            _watcher?.Dispose();
            _signal.Dispose();
            _logger.LogInformation("Service is stopping");
            return base.StopAsync(cancellationToken);
        }
    }
}