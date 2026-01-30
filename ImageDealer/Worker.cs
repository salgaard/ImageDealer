using ImageDealer.Models;
using ImageDealer.Services;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ImageDealer
{
    public class Worker : BackgroundService
    {
        private readonly ILogger<Worker> _logger;
        private readonly IFileProcessorService _fileProcessor;
        private readonly ImageDealerOptions _options;
        private readonly SemaphoreSlim _signal = new(0);
        private readonly SemaphoreSlim _processingLock;
        private readonly ProcessingController _processingController;
        private FileSystemWatcher? _watcher;

        public Worker(
            ILogger<Worker> logger,
            IFileProcessorService fileProcessor,
            ImageDealerOptions options,
            SemaphoreSlim processingLock,
            ProcessingController processingController)
        {
            _logger = logger;
            _fileProcessor = fileProcessor;
            _options = options;
            _processingLock = processingLock;
            _processingController = processingController;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("ImageDealer Worker starting");

            _fileProcessor.InitializeFolders();
            StartWatcher();

            // Initial scan in case files already exist
            _signal.Release();

            while (!stoppingToken.IsCancellationRequested)
            {
                // Wait for signal OR periodic safety wake-up
                await Task.WhenAny(
                    _signal.WaitAsync(stoppingToken),
                    Task.Delay(TimeSpan.FromMinutes(5), stoppingToken)
                );

                try
                {
                    // Respect controller: only auto-process when enabled
                    if (!_processingController.IsAutoEnabled)
                    {
                        // skip automatic processing while disabled
                        continue;
                    }

                    // Try to acquire processing lock immediately; if unavailable, skip this cycle
                    var acquired = await _processingLock.WaitAsync(0, stoppingToken).ConfigureAwait(false);
                    if (!acquired)
                    {
                        // Another process (manual trigger) is running
                        continue;
                    }

                    try
                    {
                        // Process batches until folder is empty
                        while (true)
                        {
                            var batch = _fileProcessor.GetNextBatch(_options.BatchSize);
                            if (!batch.Any()) break;

                            await _fileProcessor.ProcessBatchAsync(batch, stoppingToken);

                            // small debounce to absorb burst events
                            await Task.Delay(200, stoppingToken);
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

            _logger.LogInformation("ImageDealer Worker stopping");
        }

        private void StartWatcher()
        {
            // Ensure full path is used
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
            _watcher.Changed += (_, __) => Signal();
            _watcher.Renamed += (_, __) => Signal();
            _watcher.Deleted += (_, __) => Signal();
        }

        // Proper cleanup
        public override Task StopAsync(CancellationToken cancellationToken)
        {
            _watcher?.Dispose();
            _signal.Dispose();
            return base.StopAsync(cancellationToken);
        }
    }
}
