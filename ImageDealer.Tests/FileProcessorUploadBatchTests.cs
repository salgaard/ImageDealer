using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using ImageDealer.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImageDealer.Tests;

public class FileProcessorUploadBatchTests
{
    private sealed class FakeUploadService : IS3UploadService
    {
        public Dictionary<string, Func<UploadResult>> Behaviors { get; } = new();

        public List<(string Path, string Name)> Calls { get; } = new();

        public Task<UploadResult> UploadImageAsync(string filePath, string fileName, CancellationToken cancellationToken)
        {
            Calls.Add((filePath, fileName));
            if (Behaviors.TryGetValue(fileName, out var behavior))
                return Task.FromResult(behavior());

            return Task.FromResult(new UploadResult { Success = true, S3Key = fileName });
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

    private static FileProcessorService CreateService(
        string basePath,
        ImageDealerConfiguration options,
        FakeUploadService uploadService,
        FakeUpdateQueue queue)
    {
        options.BasePath = basePath;
        options.UploadFailedFolder = "upload-failed";
        options.UploadableFolder = "uploadable";
        options.MaxConcurrentUploads = 1;
        options.MaxConcurrentCompressions = 1;
        options.MaxRetryAttempts = 3;
        options.UploadRetryDelayMs = 1;

        Directory.CreateDirectory(Path.Combine(basePath, options.UploadableFolder));
        Directory.CreateDirectory(Path.Combine(basePath, options.UploadFailedFolder));

        var status = new StatusUpdateNotifier();

        return new FileProcessorService(
            options,
            compressionService: null!,
            uploadService,
            NullLogger<FileProcessorService>.Instance,
            status,
            queue);
    }

    [Fact]
    public void GetNextBatch_WhenBatchSizeZero_ThrowsArgumentOutOfRangeException()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var uploadService = new FakeUploadService();
        var queue = new FakeUpdateQueue();
        var service = CreateService(basePath, options, uploadService, queue);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => service.GetNextBatch(0, options.IncomingFolder));
    }

    [Fact]
    public void GetNextBatch_WhenFolderPathNull_Throws()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var uploadService = new FakeUploadService();
        var queue = new FakeUpdateQueue();
        var service = CreateService(basePath, options, uploadService, queue);

        Assert.ThrowsAny<ArgumentException>(
            () => service.GetNextBatch(5, null!));
    }

    [Fact]
    public void GetNextBatch_WhenFolderPathEmpty_ThrowsArgumentException()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var uploadService = new FakeUploadService();
        var queue = new FakeUpdateQueue();
        var service = CreateService(basePath, options, uploadService, queue);

        Assert.Throws<ArgumentException>(
            () => service.GetNextBatch(5, ""));
    }

    [Fact]
    public async Task UploadBatch_SuccessfulUploads_DeleteFilesAndEnqueueKeys()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var uploadService = new FakeUploadService();
        var queue = new FakeUpdateQueue();
        var service = CreateService(basePath, options, uploadService, queue);

        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);
        var filePath = Path.Combine(uploadablePath, "img1.jpg");
        File.WriteAllText(filePath, "data");

        var batch = new[] { new FileInfo(filePath) };

        await service.UploadBatchAsync(batch, CancellationToken.None);

        Assert.Empty(Directory.GetFiles(uploadablePath));
        Assert.Single(queue.Keys);
        Assert.Equal("img1.jpg", queue.Keys[0]);
    }

    [Fact]
    public async Task UploadBatch_NetworkUnavailable_KeepsFilesInUploadable()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var uploadService = new FakeUploadService();
        var queue = new FakeUpdateQueue();

        uploadService.Behaviors["img1.jpg"] = () => new UploadResult
        {
            Success = false,
            FailureReason = UploadFailureReason.NetworkUnavailable
        };

        var service = CreateService(basePath, options, uploadService, queue);

        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);
        var filePath = Path.Combine(uploadablePath, "img1.jpg");
        File.WriteAllText(filePath, "data");

        var batch = new[] { new FileInfo(filePath) };

        await service.UploadBatchAsync(batch, CancellationToken.None);

        Assert.Single(Directory.GetFiles(uploadablePath));
        Assert.Empty(queue.Keys);
    }

    [Fact]
    public async Task UploadBatch_OtherFailure_MovesToUploadFailed()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var uploadService = new FakeUploadService();
        var queue = new FakeUpdateQueue();

        uploadService.Behaviors["img1.jpg"] = () => new UploadResult
        {
            Success = false,
            FailureReason = UploadFailureReason.RemoteError
        };

        var service = CreateService(basePath, options, uploadService, queue);

        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);
        var failedPath = Path.Combine(basePath, options.UploadFailedFolder);
        var filePath = Path.Combine(uploadablePath, "img1.jpg");
        File.WriteAllText(filePath, "data");

        var batch = new[] { new FileInfo(filePath) };

        await service.UploadBatchAsync(batch, CancellationToken.None);

        Assert.Empty(Directory.GetFiles(uploadablePath));
        Assert.Single(Directory.GetFiles(failedPath));
        Assert.Empty(queue.Keys);
    }

    [Fact]
    public async Task UploadBatch_RetriesUntilSuccessWithinMaxAttempts()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        options.MaxRetryAttempts = 3;

        var uploadService = new FakeUploadService();
        var queue = new FakeUpdateQueue();

        int calls = 0;
        uploadService.Behaviors["img1.jpg"] = () =>
        {
            calls++;
            if (calls < 3)
            {
                return new UploadResult
                {
                    Success = false,
                    FailureReason = UploadFailureReason.RemoteError
                };
            }

            return new UploadResult
            {
                Success = true,
                S3Key = "s3/img1.jpg",
                FailureReason = UploadFailureReason.None
            };
        };

        var service = CreateService(basePath, options, uploadService, queue);

        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);
        var filePath = Path.Combine(uploadablePath, "img1.jpg");
        File.WriteAllText(filePath, "data");

        var batch = new[] { new FileInfo(filePath) };

        await service.UploadBatchAsync(batch, CancellationToken.None);

        Assert.Equal(3, calls);
        Assert.Empty(Directory.GetFiles(uploadablePath));
        Assert.Single(queue.Keys);
        Assert.Equal("s3/img1.jpg", queue.Keys[0]);
    }
}

