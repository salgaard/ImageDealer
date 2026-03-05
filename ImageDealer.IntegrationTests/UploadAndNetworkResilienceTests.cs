using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using ImageDealer.IntegrationTests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImageDealer.IntegrationTests;

public class UploadAndNetworkResilienceTests
{
    private sealed class FakeNetworkHealthService : INetworkHealthService
    {
        public bool IsOnline { get; set; }
        public DateTimeOffset? LastCheckUtc => DateTimeOffset.UtcNow;
        public Task WaitForOnlineAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeS3UploadService : IS3UploadService
    {
        public FakeNetworkHealthService Network { get; }

        public FakeS3UploadService(FakeNetworkHealthService network) => Network = network;

        public Task<UploadResult> UploadImageAsync(string filePath, string fileName, CancellationToken cancellationToken)
        {
            if (!Network.IsOnline)
            {
                return Task.FromResult(new UploadResult
                {
                    Success = false,
                    FailureReason = UploadFailureReason.NetworkUnavailable
                });
            }

            return Task.FromResult(new UploadResult
            {
                Success = true,
                S3Key = $"s3://bucket/{fileName}",
                FailureReason = UploadFailureReason.None
            });
        }
    }

    private sealed class FakeUpdateQueue : IProductImageUpdateQueue
    {
        public List<string> Keys { get; } = new();

        public ValueTask EnqueueAsync(string s3Key, CancellationToken cancellationToken = default)
        {
            Keys.Add(s3Key);
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task NetworkFlapping_DoesNotLoseFilesAndResumesOnReconnect()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        options.UploadableFolder = "uploadable";
        options.UploadFailedFolder = "upload-failed";
        options.FailedFolder = "failed";
        options.MaxConcurrentUploads = 1;
        options.MaxConcurrentCompressions = 1;
        options.MaxRetryAttempts = 2;
        options.UploadRetryDelayMs = 1;

        Directory.CreateDirectory(Path.Combine(basePath, options.UploadableFolder));
        Directory.CreateDirectory(Path.Combine(basePath, options.UploadFailedFolder));

        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);
        var file1 = Path.Combine(uploadablePath, "img1.jpg");
        var file2 = Path.Combine(uploadablePath, "img2.jpg");
        File.WriteAllText(file1, "data1");
        File.WriteAllText(file2, "data2");

        var network = new FakeNetworkHealthService { IsOnline = false };
        var uploadSvc = new FakeS3UploadService(network);
        var queue = new FakeUpdateQueue();

        var compressionLogger = new ImageDealer.Logging.FileLogger(Path.Combine(basePath, "compression.log"), enabled: false);
        var uploadLogger = new ImageDealer.Logging.FileLogger(Path.Combine(basePath, "upload.log"), enabled: false);
        var metricsLogger = new ImageDealer.Logging.FileLogger(Path.Combine(basePath, "metrics.log"), enabled: false);
        var algoLogger = new ImageDealer.Logging.FileLogger(Path.Combine(basePath, "compression_algo.log"), enabled: false);

        var status = new StatusUpdateNotifier();
        var metrics = new ImageDealer.Monitoring.SystemMetricsCollector(NullLogger<ImageDealer.Monitoring.SystemMetricsCollector>.Instance);

        var fileProcessor = new FileProcessorService(
            options,
            compressionService: null!,
            uploadSvc,
            NullLogger<FileProcessorService>.Instance,
            metricsLogger,
            compressionLogger,
            uploadLogger,
            algoLogger,
            status,
            queue,
            metrics);

        var batch = new DirectoryInfo(uploadablePath).GetFiles();

        // First run while offline: files should remain in uploadable.
        await fileProcessor.UploadBatchAsync(batch, CancellationToken.None);
        Assert.Equal(2, new DirectoryInfo(uploadablePath).GetFiles().Length);
        Assert.Empty(queue.Keys);

        // Now bring network online and run again.
        network.IsOnline = true;
        batch = new DirectoryInfo(uploadablePath).GetFiles();
        await fileProcessor.UploadBatchAsync(batch, CancellationToken.None);

        Assert.Empty(new DirectoryInfo(uploadablePath).GetFiles());
        Assert.Equal(2, queue.Keys.Count);
    }
}

