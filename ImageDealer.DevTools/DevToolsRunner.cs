using ImageDealer.DevTools.Logging;
using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace ImageDealer.DevTools;

/// <summary>
/// Entry point for benchmark modes, invoked via reflection from the main ImageDealer app
/// when --benchmark-compress, --benchmark-upload, or --benchmark-algorithm is passed.
/// </summary>
public static class DevToolsRunner
{
    /// <summary>Runs the requested benchmark mode. Returns exit code (0 = success).</summary>
    public static int Run(string[] args)
    {
        string? mode = null;
        string? folder = null;
        int batches = 0;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.Equals("--benchmark-compress", StringComparison.OrdinalIgnoreCase))
                mode = "compress";
            else if (arg.Equals("--benchmark-upload", StringComparison.OrdinalIgnoreCase))
                mode = "upload";
            else if (arg.Equals("--benchmark-algorithm", StringComparison.OrdinalIgnoreCase))
                mode = "algorithm";
            else if (arg.Equals("--folder", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                folder = args[++i];
            else if (arg.Equals("--batches", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length && int.TryParse(args[++i], out var b) && b > 0)
                batches = b;
        }

        if (string.IsNullOrEmpty(mode))
        {
            Console.WriteLine("Usage: ImageDealer --benchmark-compress|--benchmark-upload|--benchmark-algorithm [options]");
            Console.WriteLine("  --benchmark-compress   Compress batch with logging (from incoming by default)");
            Console.WriteLine("  --benchmark-upload     Upload batch with logging (from uploadable by default)");
            Console.WriteLine("  --benchmark-algorithm  Run algorithm benchmark per file (from incoming by default)");
            Console.WriteLine("  --folder <path>        Override folder name (e.g. incoming, uploadable)");
            Console.WriteLine("  --batches <N>          Run N batches, seeding from TestImagesPath with BatchSize and TestIntervalSeconds (compress/algorithm only)");
            return 1;
        }

        try
        {
            var builder = Host.CreateApplicationBuilder(args);

            builder.Services.Configure<ImageDealerConfiguration>(builder.Configuration.GetSection(ImageDealerConfiguration.SectionName));
            builder.Services.Configure<BenchmarkConfiguration>(builder.Configuration.GetSection(BenchmarkConfiguration.SectionName));
            builder.Services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ImageDealerConfiguration>>().Value);
            builder.Services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<BenchmarkConfiguration>>().Value);
            builder.Services.AddSingleton<IImageCompressionService, ImageCompressionService>();
            builder.Services.AddSingleton<FakeS3UploadService>();
            builder.Services.AddSingleton<IS3UploadService>(sp => sp.GetRequiredService<FakeS3UploadService>());
            builder.Services.AddSingleton<FakeProductImageUpdateQueue>();
            builder.Services.AddSingleton<IProductImageUpdateQueue>(sp => sp.GetRequiredService<FakeProductImageUpdateQueue>());

            var host = builder.Build();
            var config = host.Services.GetRequiredService<ImageDealerConfiguration>();
            var benchmarkConfig = host.Services.GetRequiredService<BenchmarkConfiguration>();
            var logsDir = Path.Combine(config.BasePath, "logs");

            using var compressionLogger = new FileLogger(Path.Combine(logsDir, "compression.log"), true);
            using var uploadLogger = new FileLogger(Path.Combine(logsDir, "upload.log"), true);
            using var algorithmLogger = new FileLogger(Path.Combine(logsDir, "algorithm.log"), true);

            var batchRunner = new FileProcessorBatchRunner(
                config,
                host.Services.GetRequiredService<IImageCompressionService>(),
                host.Services.GetRequiredService<IS3UploadService>(),
                host.Services.GetRequiredService<ILogger<FileProcessorBatchRunner>>(),
                compressionLogger,
                uploadLogger,
                algorithmLogger,
                host.Services.GetRequiredService<IProductImageUpdateQueue>());

            var batchCount = batches > 0 ? batches : benchmarkConfig.BenchmarkBatches;

            if (batchCount > 1 && (mode == "compress" || mode == "algorithm"))
            {
                return RunMultiBatch(batchRunner, config, benchmarkConfig, mode, batchCount, compressionLogger, algorithmLogger, logsDir);
            }

            var folderPath = folder ?? (mode == "upload" ? config.UploadableFolder : config.IncomingFolder);
            var fullPath = Path.Combine(config.BasePath, folderPath);

            if (!Directory.Exists(fullPath))
            {
                Console.WriteLine($"Error: Folder not found: {fullPath}");
                return 1;
            }

            var imageExtensions = new[] { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif" };
            var files = new DirectoryInfo(fullPath)
                .GetFiles()
                .Where(f => imageExtensions.Contains(f.Extension.ToLowerInvariant()))
                .OrderBy(f => f.CreationTimeUtc)
                .Take(config.CompressionBatchSize)
                .Cast<FileInfo>()
                .ToList();

            if (files.Count == 0)
            {
                Console.WriteLine($"No image files found in {fullPath}");
                return 0;
            }

            Console.WriteLine($"Running {mode} benchmark on {files.Count} files from {folderPath}...");

            var sw = Stopwatch.StartNew();
            var task = mode switch
            {
                "compress" => batchRunner.ProcessBatchForTestingWithoutUploadAsync(files, CancellationToken.None),
                "upload" => batchRunner.UploadBatchForTestingAsync(files, CancellationToken.None),
                "algorithm" => batchRunner.ProcessBatchForTestingAlgorithmWithoutUploadAsync(files, CancellationToken.None),
                _ => throw new InvalidOperationException($"Unknown mode: {mode}")
            };
            task.GetAwaiter().GetResult();
            sw.Stop();

            Console.WriteLine($"Done in {sw.ElapsedMilliseconds} ms. Logs written to {logsDir}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Benchmark failed: {ex.Message}");
            return 1;
        }
    }

    private static int RunMultiBatch(
        FileProcessorBatchRunner batchRunner,
        ImageDealerConfiguration config,
        BenchmarkConfiguration benchmarkConfig,
        string mode,
        int batchCount,
        FileLogger compressionLogger,
        FileLogger algorithmLogger,
        string logsDir)
    {
        var testImagesPath = benchmarkConfig.TestImagesPath;
        if (!Directory.Exists(testImagesPath))
        {
            Console.WriteLine($"Error: TestImagesPath not found: {testImagesPath}");
            return 1;
        }

        var imageExtensions = new[] { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif" };
        var sourceFiles = new DirectoryInfo(testImagesPath)
            .GetFiles()
            .Where(f => imageExtensions.Contains(f.Extension.ToLowerInvariant()))
            .OrderBy(f => f.CreationTimeUtc)
            .ToList();

        if (sourceFiles.Count == 0)
        {
            Console.WriteLine($"No image files found in TestImagesPath: {testImagesPath}");
            return 1;
        }

        var incomingPath = Path.Combine(config.BasePath, config.IncomingFolder);
        Directory.CreateDirectory(incomingPath);

        var batchSize = Math.Min(benchmarkConfig.BatchSize, sourceFiles.Count);
        var interval = TimeSpan.FromSeconds(benchmarkConfig.TestIntervalSeconds);

        Console.WriteLine($"Running {batchCount} batches (BatchSize={batchSize}, TestIntervalSeconds={benchmarkConfig.TestIntervalSeconds}) from {testImagesPath}...");

        var totalSw = Stopwatch.StartNew();
        int index = 0;

        for (int b = 0; b < batchCount; b++)
        {
            var batch = new List<FileInfo>();
            for (int i = 0; i < batchSize; i++)
            {
                var src = sourceFiles[index];
                index = (index + 1) % sourceFiles.Count;
                var destPath = Path.Combine(incomingPath, src.Name);
                src.CopyTo(destPath, overwrite: true);
                batch.Add(new FileInfo(destPath));
            }

            var batchSw = Stopwatch.StartNew();
            var task = mode switch
            {
                "compress" => batchRunner.ProcessBatchForTestingWithoutUploadAsync(batch, CancellationToken.None),
                "algorithm" => batchRunner.ProcessBatchForTestingAlgorithmWithoutUploadAsync(batch, CancellationToken.None),
                _ => throw new InvalidOperationException($"Multi-batch not supported for mode: {mode}")
            };
            task.GetAwaiter().GetResult();
            batchSw.Stop();

            Console.WriteLine($"  Batch {b + 1}/{batchCount} done in {batchSw.ElapsedMilliseconds} ms");

            if (b < batchCount - 1 && interval > TimeSpan.Zero)
            {
                Thread.Sleep(interval);
            }
        }

        totalSw.Stop();
        Console.WriteLine($"All {batchCount} batches done in {totalSw.ElapsedMilliseconds} ms. Logs written to {logsDir}");
        return 0;
    }

    private sealed class FakeS3UploadService : IS3UploadService
    {
        public Task<UploadResult> UploadImageAsync(string filePath, string fileName, CancellationToken cancellationToken) =>
            Task.FromResult(new UploadResult { Success = false, FailureReason = UploadFailureReason.NetworkUnavailable });
    }

    private sealed class FakeProductImageUpdateQueue : IProductImageUpdateQueue
    {
        public ValueTask EnqueueAsync(string s3Key, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }
}
