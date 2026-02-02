using ImageDealer.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Services.BackgroundServices
{
    public class ImageDealerBackgroundService : BackgroundService
    {
        private readonly ILogger<ImageDealerBackgroundService> _logger;
        private readonly IFileProcessorService _fileProcessor;
        private readonly ImageDealerOptions _options;
        private readonly SemaphoreSlim _signal = new SemaphoreSlim(0);
        private readonly SemaphoreSlim _processingLock;
        private readonly ProcessingControllerService _processingController;
        private FileSystemWatcher? _watcher;

        public ImageDealerBackgroundService(
            ILogger<ImageDealerBackgroundService> logger,
            IFileProcessorService fileProcessor,
            ImageDealerOptions options,
            SemaphoreSlim processingLock,
            ProcessingControllerService processingController)
        {
            _logger = logger;
            _fileProcessor = fileProcessor;
            _options = options;
            _processingLock = processingLock;
            _processingController = processingController;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("ImageDealer background service starting");

            _fileProcessor.InitializeFolders();
            StartWatcher();

            _signal.Release();

            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.WhenAny(
                    _signal.WaitAsync(stoppingToken),
                    Task.Delay(TimeSpan.FromSeconds(5), stoppingToken)
                );

                try
                {
                    if (!_processingController.IsAutoEnabled)
                    {
                        continue;
                    }

                    var acquired = await _processingLock.WaitAsync(0, stoppingToken).ConfigureAwait(false);
                    if (!acquired)
                    {
                        continue;
                    }

                    try
                    {
                        while (true)
                        {
                            var batch = _fileProcessor.GetNextBatch(_options.BatchSize);
                            if (!batch.Any()) break;

                            // Choose processing method based on configuration
                            // Use ProcessBatchAsync for production (single format, uploads to S3)
                            //await _fileProcessor.ProcessBatchAsync(batch, stoppingToken);

                            // Test/Benchmark mode: compresses to all formats for comparison, deletes all files
                            await _fileProcessor.ProcessBatchWithAllFormatsAsync(batch, stoppingToken);

                            await Task.Delay(1000, stoppingToken);
                        }
                    }
                    finally
                    {
                        _processingLock.Release();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error processing batch");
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
                NotifyFilter =
                    NotifyFilters.FileName |
                    NotifyFilters.Size |
                    NotifyFilters.LastWrite
            };

            void Signal() => _signal.Release();

            _watcher.Created += (_, __) => Signal();
        }

        public override Task StopAsync(CancellationToken cancellationToken)
        {
            _watcher?.Dispose();
            _signal.Dispose();
            return base.StopAsync(cancellationToken);
        }
    }
}