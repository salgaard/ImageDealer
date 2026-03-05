using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using ImageDealer.Tests.TestHelpers;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImageDealer.Tests;

public class OrchestratorBackgroundServiceTests
{
    private sealed class FakeFileProcessorService : IFileProcessorService
    {
        public int CompressCalls { get; private set; }
        public int UploadCalls { get; private set; }

        public IReadOnlyList<FileInfo> NextBatch { get; set; } = Array.Empty<FileInfo>();

        public void InitializeFolders() { }

        public IReadOnlyList<FileInfo> GetNextBatch(int batchSize, string filePath) => NextBatch;

        public Task CompressBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken)
        {
            CompressCalls++;
            NextBatch = Array.Empty<FileInfo>();
            return Task.CompletedTask;
        }

        public Task UploadBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken)
        {
            UploadCalls++;
            NextBatch = Array.Empty<FileInfo>();
            return Task.CompletedTask;
        }

        // Not used in these tests
        public Task ProcessBatchWithAllFormatsTestAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ProcessBatchForTestingWithoutUploadAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task UploadBatchForTestingAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ProcessBatchForTestingAlgorithmWithoutUploadAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ProcessBatchForTestingWithoutUploadNoParalellismAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeApplicationLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    private sealed class FakeNetworkHealth : INetworkHealthService
    {
        public bool IsOnline { get; set; } = true;
        public DateTimeOffset? LastCheckUtc => DateTimeOffset.UtcNow;
        public Task WaitForOnlineAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static async Task InvokeRunProcessingLoopAsync(ImageDealerBackgroundService svc, CancellationToken ct)
    {
        var method = typeof(ImageDealerBackgroundService)
            .GetMethod("RunProcessingLoopAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        await (Task)method.Invoke(svc, new object[] { ct })!;
    }

    private static async Task InvokeRunUploadLoopAsync(ImageUploadBackgroundService svc, CancellationToken ct)
    {
        var method = typeof(ImageUploadBackgroundService)
            .GetMethod("RunUploadLoopAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        await (Task)method.Invoke(svc, new object[] { ct })!;
    }

    [Fact]
    public async Task ImageDealerBackgroundService_CompressesBatchesWhileAutoEnabled()
    {
        var options = new ImageDealerConfiguration
        {
            BasePath = ImageDealerTestConfig.CreateTempBasePath(),
            IncomingFolder = "incoming",
            CompressionBatchSize = 10
        };

        var fileProcessor = new FakeFileProcessorService
        {
            NextBatch = new[] { new FileInfo(Path.Combine(options.BasePath, "dummy.jpg")) }
        };

        var controller = new ProcessingControllerService();
        var lifetime = new FakeApplicationLifetime();
        var status = new StatusUpdateNotifier();

        var svc = new ImageDealerBackgroundService(
            NullLogger<ImageDealerBackgroundService>.Instance,
            fileProcessor,
            options,
            controller,
            lifetime,
            status);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await InvokeRunProcessingLoopAsync(svc, cts.Token);

        Assert.True(fileProcessor.CompressCalls >= 1);
    }

    [Fact]
    public async Task ImageUploadBackgroundService_RespectsNetworkOffline()
    {
        var options = new ImageDealerConfiguration
        {
            BasePath = ImageDealerTestConfig.CreateTempBasePath(),
            UploadableFolder = "uploadable",
            UploadBatchSize = 10
        };

        var fileProcessor = new FakeFileProcessorService
        {
            NextBatch = new[] { new FileInfo(Path.Combine(options.BasePath, "to-upload.jpg")) }
        };

        var controller = new ProcessingControllerService();
        var lifetime = new FakeApplicationLifetime();
        var status = new StatusUpdateNotifier();
        var network = new FakeNetworkHealth { IsOnline = false };

        var svc = new ImageUploadBackgroundService(
            NullLogger<ImageUploadBackgroundService>.Instance,
            fileProcessor,
            options,
            controller,
            lifetime,
            status,
            network);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await InvokeRunUploadLoopAsync(svc, cts.Token);

        // Network was offline the whole time; upload loop should not call UploadBatchAsync.
        Assert.Equal(0, fileProcessor.UploadCalls);
    }
}

