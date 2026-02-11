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
    public class ImageDealerBackgroundService : BackgroundService
    {
        private readonly IHostApplicationLifetime _lifetime;
        private readonly ILogger<ImageDealerBackgroundService> _logger;
        private readonly IFileProcessorService _fileProcessor;
        private readonly ImageDealerConfiguration _options;
        private readonly ProcessingControllerService _processingController;
        private readonly StatusUpdateNotifier _statusNotifier;
        private readonly SemaphoreSlim _signal = new(1, 1);
        private FileSystemWatcher? _watcher;

        public ImageDealerBackgroundService(
            ILogger<ImageDealerBackgroundService> logger,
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
            _logger.LogInformation("ImageDealer background service starting");

            Task signalWaitTask = _signal.WaitAsync(stoppingToken);
            Task? autoWaitTask = null;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (signalWaitTask.IsCompleted)
                    {
                        signalWaitTask = _signal.WaitAsync(stoppingToken);
                    }

                    var waitTasks = new List<Task>
                    {
                        signalWaitTask,
                        Task.Delay(TimeSpan.FromMinutes(5), stoppingToken)
                    };

                    if (!_processingController.IsAutoEnabled)
                    {
                        if (autoWaitTask == null || autoWaitTask.IsCompleted)
                        {
                            autoWaitTask = _processingController.WaitForAutoEnabledAsync(stoppingToken);
                        }

                        waitTasks.Add(autoWaitTask);
                    }
                    else
                    {
                        autoWaitTask = null;
                    }

                    await Task.WhenAny(waitTasks);

                    _statusNotifier.RequestStatusUpdate();

                    if (!_processingController.IsAutoEnabled)
                        continue;

                    var nextBatch = _fileProcessor.GetNextBatch(_options.BatchSize);
                    while (nextBatch.Any())
                    {
                        // Use production or test processing method
                        await _fileProcessor.ProcessBatchAsync(nextBatch, stoppingToken);
                        //await _fileProcessor.ProcessBatchWithAllFormatsTestAsync(batch, stoppingToken);

                        _statusNotifier.RequestStatusUpdate();

                        await Task.Delay(500, stoppingToken);

                        nextBatch = _fileProcessor.GetNextBatch(_options.BatchSize);
                    }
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


        private void StartWatcher()
        {
            var watchPath = Path.Combine(_options.BasePath, _options.IncomingFolder);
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