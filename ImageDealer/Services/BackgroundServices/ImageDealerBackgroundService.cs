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
        private readonly ILogger<ImageDealerBackgroundService> _logger;
        private readonly IFileProcessorService _fileProcessor;
        private readonly ImageDealerOptions _options;
        private readonly ProcessingControllerService _processingController;
        private readonly NamedPipeServer _pipeServer;
        private readonly SemaphoreSlim _signal = new(0);
        private FileSystemWatcher? _watcher;
        private bool filesAvailable = false;

        public ImageDealerBackgroundService(
            ILogger<ImageDealerBackgroundService> logger,
            IFileProcessorService fileProcessor,
            ImageDealerOptions options,
            ProcessingControllerService processingController,
            NamedPipeServer pipeServer)
        {
            _logger = logger;
            _fileProcessor = fileProcessor;
            _fileProcessor.NamedPipeServer = pipeServer;
            _options = options;
            _processingController = processingController;
            _pipeServer = pipeServer;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("ImageDealer background service starting");
            _fileProcessor.InitializeFolders();
            StartWatcher();

            _signal.Release();

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.WhenAny(
                        _signal.WaitAsync(stoppingToken),
                        Task.Delay(TimeSpan.FromMinutes(5), stoppingToken)
                    );

                    await _pipeServer.PushStatusUpdateAsync(stoppingToken);

                    if (!_processingController.IsAutoEnabled)
                        continue;

                    while (filesAvailable)
                    {
                        var batch = _fileProcessor.GetNextBatch(_options.BatchSize);
                        if (!batch.Any())
                        {
                            filesAvailable = false;
                            continue;
                        }

                        // Use production or test processing method
                        // await _fileProcessor.ProcessBatchAsync(batch, stoppingToken);
                        await _fileProcessor.ProcessBatchWithAllFormatsTestAsync(batch, stoppingToken);

                        await Task.Delay(500, stoppingToken);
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

            _watcher.Created += (_, __) => Signal();
            _watcher.Changed += (_, __) => Signal();
        }

        private void Signal()
        {
            filesAvailable = true;
            _signal.Release();
        }

        public override Task StopAsync(CancellationToken cancellationToken)
        {
            _watcher?.Dispose();
            _signal.Dispose();
            return base.StopAsync(cancellationToken);
        }
    }
}