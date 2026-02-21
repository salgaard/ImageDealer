using ImageDealer.Models;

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

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _processingController.WaitForAutoEnabledAsync(stoppingToken);

                    if (_testImagesExist)
                    {
                        if (index >= _testImages.Count) index = 0;
                        var batch = _testImages.Skip(index).Take(_testingConfiguration.BatchSize).ToList();
                        CopyToIncoming(batch);
                        index = (index + _testingConfiguration.BatchSize) % _testImages.Count;
                    }

                    await Task.Delay(TimeSpan.FromSeconds(_testingConfiguration.TestIntervalSeconds), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in Test Images Background Service");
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

                if (Directory.EnumerateFiles(incomingPath).Any()) return;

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