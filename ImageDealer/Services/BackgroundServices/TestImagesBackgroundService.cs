using ImageDealer.Models;
using System.Diagnostics;

namespace ImageDealer.Services.BackgroundServices
{
    public class TestImagesBackgroundService : BackgroundService
    {
        private readonly ILogger<TestImagesBackgroundService> _logger;
        private readonly IConfiguration _configuration;
        private readonly ImageDealerConfiguration _options;
        private readonly TestingConfiguration _testingConfiguration;
        private readonly ProcessingControllerService _processingController;
        private IReadOnlyList<FileInfo> _testImages = Array.Empty<FileInfo>();
        private bool _testImagesExist = false;

        public TestImagesBackgroundService(
            ILogger<TestImagesBackgroundService> logger,
            IConfiguration configuration,
            ImageDealerConfiguration options,
            TestingConfiguration testingConfiguration,
            ProcessingControllerService processingController)
        {
            _logger = logger;
            _configuration = configuration;
            _options = options;
            _testingConfiguration = testingConfiguration;
            _processingController = processingController;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            int index = 0;
            Stopwatch stopwatch = new Stopwatch();

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    stopwatch.Restart();
                    await _processingController.WaitForAutoEnabledAsync(stoppingToken);

                    if (_testImagesExist)
                    {
                        var batch = new List<FileInfo>();
                        for (int i = 0; i < _testingConfiguration.BatchSize; i++)
                        {
                            batch.Add(_testImages[index]);
                            index = (index + 1) % _testImages.Count;
                        }

                        CopyToIncoming(batch);
                    }

                    var delay = TimeSpan.FromSeconds(_testingConfiguration.TestIntervalSeconds) - stopwatch.Elapsed;
                    if (delay > TimeSpan.Zero)
                    {
                        await Task.Delay(delay, stoppingToken);
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in Test Images Background Service");
                    await Task.Delay(1000, stoppingToken);
                }
            }
        }

        private IReadOnlyList<FileInfo> LoadTestImages()
        {
            var testImagesPath = _testingConfiguration.TestImagesPath;

            if (!Directory.Exists(testImagesPath))
                return Array.Empty<FileInfo>();

            return new DirectoryInfo(testImagesPath)
                .GetFiles()
                .OrderBy(f => f.CreationTimeUtc)
                .ToList();
        }

        private void CopyToIncoming(IReadOnlyList<FileInfo> fileInfos)
        {
            try
            {
                var incomingPath = Path.Combine(_options.BasePath, _options.IncomingFolder);
                Directory.CreateDirectory(incomingPath);

                foreach (var fileInfo in fileInfos)
                {
                    var destFilePath = Path.Combine(incomingPath, fileInfo.Name);
                    fileInfo.CopyTo(destFilePath, overwrite: true);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error copying test images to incoming folder");
            }
        }

        public override Task StartAsync(CancellationToken cancellationToken)
        {
            _testImages = LoadTestImages();
            if(_testImages.Count > 0) _testImagesExist = true;
            _logger.LogInformation("Test Images Background Service is starting");
            return base.StartAsync(cancellationToken);
        }

        public override Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Test Images Background Service is stopping");
            return base.StopAsync(cancellationToken);
        }
    }
}