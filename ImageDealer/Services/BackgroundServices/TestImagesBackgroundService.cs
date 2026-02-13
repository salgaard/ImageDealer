using ImageDealer.Models;
using Microsoft.Extensions.FileSystemGlobbing;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using static NetVips.Enums;

namespace ImageDealer.Services.BackgroundServices
{
    public class TestImagesBackgroundService : BackgroundService
    {
        private readonly ILogger<TestImagesBackgroundService> _logger;
        private readonly IConfiguration _configuration;
        private readonly ImageDealerConfiguration _options;
        private readonly int testIntervalSeconds = 2;

        public TestImagesBackgroundService(
            ILogger<TestImagesBackgroundService> logger,
            IConfiguration configuration,
            ImageDealerConfiguration options)
        {
            _logger = logger;
            _configuration = configuration;
            _options = options;
            testIntervalSeconds = _configuration.GetValue<int>("Testing:TestIntervalSeconds", 2);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var images = GetTestImages();
                    CopyToIncoming(images);

                    await Task.Delay(TimeSpan.FromSeconds(testIntervalSeconds), stoppingToken);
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
            var basePath = Directory.GetCurrentDirectory();
            var testImagesPath = _configuration.GetValue<string>("Testing:TestImagesPath");
            var combined = Path.Combine(basePath, testImagesPath!);
            if (!Directory.Exists(combined))
                return Array.Empty<FileInfo>();

            var files = new DirectoryInfo(combined)
                .GetFiles()
                .OrderBy(f => f.CreationTimeUtc)
                .ToList();

            return files;
        }

        private void CopyToIncoming(IReadOnlyList<FileInfo> fileInfos)
        {
            try
            {
                var incomingPath = Path.Combine(_options.BasePath, _options.IncomingFolder);
                Directory.CreateDirectory(incomingPath);

                if (!Directory.GetFiles(incomingPath).Any())
                {
                    foreach (var fileInfo in fileInfos)
                    {
                        var destFilePath = Path.Combine(incomingPath, fileInfo.Name);
                        fileInfo.CopyTo(destFilePath);
                    }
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
