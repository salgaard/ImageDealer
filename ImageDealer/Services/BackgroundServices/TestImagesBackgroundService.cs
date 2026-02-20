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
        private const int BatchSize = 3;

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

                    var images = GetTestImages();
                    if (images.Count > 0)
                    {
                        if (index >= images.Count) index = 0;
                        var batch = images.Skip(index).Take(BatchSize).ToList();
                        CopyToIncoming(batch);
                        index = (index + BatchSize) % images.Count;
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

        private IReadOnlyList<FileInfo> GetTestImages()
        {
            var testImagesPath = _configuration.GetValue<string>("Testing:TestImagesPath");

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

                if (Directory.GetFiles(incomingPath).Length != 0)
                    return;

                foreach (var fileInfo in fileInfos)
                {
                    var destFilePath = Path.Combine(incomingPath, fileInfo.Name);
                    fileInfo.CopyTo(destFilePath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error copying test images to incoming folder");
            }
        }

        public override Task StartAsync(CancellationToken cancellationToken)
        {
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