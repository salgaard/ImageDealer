using System.Diagnostics;
using ImageDealer.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ImageDealer.DevTools;

/// <summary>
/// Continuously copies test images from a configured folder into the pipeline's incoming directory,
/// enabling production setup testing without a real inspection program.
/// </summary>
public sealed class TestImageFeederBackgroundService : BackgroundService
{
    private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif" };

    private readonly ImageDealerConfiguration _imageDealerConfig;
    private readonly IConfiguration _configuration;
    private readonly ILogger<TestImageFeederBackgroundService> _logger;

    public TestImageFeederBackgroundService(
        IOptions<ImageDealerConfiguration> imageDealerConfig,
        IConfiguration configuration,
        ILogger<TestImageFeederBackgroundService> logger)
    {
        _imageDealerConfig = imageDealerConfig.Value;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var testImagesPath = _configuration["DevTools:Benchmark:TestImagesPath"] ?? string.Empty;
        var batchSize = _configuration.GetValue<int>("DevTools:Benchmark:BatchSize", 3);
        var intervalSeconds = _configuration.GetValue<double>("DevTools:Benchmark:TestIntervalSeconds", 0.5);

        if (string.IsNullOrWhiteSpace(testImagesPath) || !Directory.Exists(testImagesPath))
        {
            _logger.LogWarning("TestImageFeederBackgroundService disabled: TestImagesPath not configured or not found: {Path}", testImagesPath);
            return;
        }

        var sourceFiles = new DirectoryInfo(testImagesPath)
            .GetFiles()
            .Where(f => ImageExtensions.Contains(f.Extension.ToLowerInvariant()))
            .OrderBy(f => f.CreationTimeUtc)
            .ToList();

        if (sourceFiles.Count == 0)
        {
            _logger.LogWarning("TestImageFeederBackgroundService disabled: No image files in {Path}", testImagesPath);
            return;
        }

        var incomingPath = Path.Combine(_imageDealerConfig.BasePath, _imageDealerConfig.IncomingFolder);
        Directory.CreateDirectory(incomingPath);

        batchSize = Math.Min(batchSize, sourceFiles.Count);
        var interval = TimeSpan.FromSeconds(intervalSeconds);

        _logger.LogInformation("TestImageFeederBackgroundService starting: copying {BatchSize} images every {Interval}s from {Path}",
            batchSize, intervalSeconds, testImagesPath);

        int index = 0;
        var stopwatch = Stopwatch.StartNew();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                stopwatch.Restart();

                for (int i = 0; i < batchSize; i++)
                {
                    var src = sourceFiles[index];
                    index = (index + 1) % sourceFiles.Count;

                    // Copy .ini sidecar first so it exists when FileProcessorService discovers the image.
                    // Only copy if destination does not exist - avoids overwriting while FileProcessorService has it open.
                    var iniName = Path.GetFileNameWithoutExtension(src.Name) + ".ini";
                    var iniSrc = Path.Combine(src.DirectoryName ?? string.Empty, iniName);
                    var iniDest = Path.Combine(incomingPath, iniName);
                    if (File.Exists(iniSrc) && !File.Exists(iniDest))
                    {
                        try
                        {
                            File.Copy(iniSrc, iniDest);
                        }
                        catch (IOException)
                        {
                            // File may have been created by a prior copy or is in use; skip
                        }
                    }

                    var destPath = Path.Combine(incomingPath, src.Name);
                    src.CopyTo(destPath, overwrite: true);
                }

                var delay = interval - stopwatch.Elapsed;
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in TestImageFeederBackgroundService loop");
                var delay = interval - stopwatch.Elapsed;
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, stoppingToken);
                }
            }
        }

        _logger.LogInformation("TestImageFeederBackgroundService stopped");
    }
}
