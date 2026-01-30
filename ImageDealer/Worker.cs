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
        //private readonly INamedPipeService _namedPipeService;
        private readonly ImageDealerOptions _options;
        private readonly SemaphoreSlim _signal = new(0);
        private FileSystemWatcher? _watcher;

        public Worker(
            ILogger<Worker> logger,
            IFileProcessorService fileProcessor,
            //INamedPipeService namedPipeService,
            ImageDealerOptions options)
        {
            _logger = logger;
            _fileProcessor = fileProcessor;
            //_namedPipeService = namedPipeService;
            _options = options;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("ImageDealer Worker starting");

            _fileProcessor.InitializeFolders();
            StartWatcher();

            // Initial scan in case files already exist
            _signal.Release();

            // Optionally, start named pipe service
            //var pipeTask = Task.Run(() => _namedPipeService.StartAsync(stoppingToken), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                // Wait for signal OR periodic safety wake-up
                await Task.WhenAny(
                    _signal.WaitAsync(stoppingToken),
                    Task.Delay(TimeSpan.FromMinutes(5), stoppingToken)
                );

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
