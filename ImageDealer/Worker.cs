using ImageDealer.Models;
using ImageDealer.Services;

namespace ImageDealer
{
    public class Worker : BackgroundService
    {
        private readonly ILogger<Worker> _logger;
        private readonly IFileProcessorService _fileProcessor;
        private readonly INamedPipeService _namedPipeService;
        private readonly ImageDealerOptions _options;

        public Worker(
            ILogger<Worker> logger,
            IFileProcessorService fileProcessor,
            INamedPipeService namedPipeService,
            ImageDealerOptions options)
        {
            _logger = logger;
            _fileProcessor = fileProcessor;
            _namedPipeService = namedPipeService;
            _options = options;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("ImageDealer Worker starting");

            // Initialize folders
            _fileProcessor.InitializeFolders();

            // Start named pipe service in background
            var pipeTask = Task.Run(() => _namedPipeService.StartAsync(stoppingToken), stoppingToken);

            // Main processing loop
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _fileProcessor.ProcessFilesAsync(stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in main processing loop");
                }

                await Task.Delay(_options.ProcessingIntervalMs, stoppingToken);
            }

            _logger.LogInformation("ImageDealer Worker stopping");
        }
    }
}
