using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using ImageDealer.Tests.Fakes;
using ImageDealer.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Contracts.Responses;
using Shared.Serialization;
using System.Text.Json;

namespace ImageDealer.Tests;

public class StatusBuilderTests
{
    private static ImageDealerConfiguration CreateConfig(string basePath)
    {
        var opts = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        opts.CompressingFolder = "compressing";
        opts.IncomingFolder = "incoming";
        opts.UploadableFolder = "uploadable";
        opts.CompressionFailedFolder = "compression-failed";
        opts.UploadFailedFolder = "upload-failed";
        opts.UploadStagingFailedFolder = "upload-staging-failed";
        opts.PendingProductUpdatesFileName = "pending.json";
        opts.FailedProductUpdatesFileName = "failed.json";
        opts.DeadLetterProductUpdatesFileName = "deadletter.json";
        return opts;
    }

    [Fact]
    public void Build_ReturnsCorrectStatusResponse_WithFolderCounts()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var config = CreateConfig(basePath);

        var incomingPath = Path.Combine(basePath, config.IncomingFolder);
        var compressingPath = Path.Combine(basePath, config.CompressingFolder);
        var uploadablePath = Path.Combine(basePath, config.UploadableFolder);
        Directory.CreateDirectory(incomingPath);
        Directory.CreateDirectory(compressingPath);
        Directory.CreateDirectory(uploadablePath);

        File.WriteAllText(Path.Combine(incomingPath, "a.jpg"), "x");
        File.WriteAllText(Path.Combine(incomingPath, "b.png"), "x");
        File.WriteAllText(Path.Combine(compressingPath, "c.png"), "x");

        var controller = new ProcessingControllerService();
        controller.StopAuto();
        var networkHealth = new FakeNetworkHealthService();
        networkHealth.SetApiReachable(true);
        var failureCounters = new FakeStatusFailureCounters(0, 0, 0, 0);

        var builder = new StatusBuilder(
            config,
            controller,
            NullLogger<StatusBuilder>.Instance,
            networkHealth,
            failureCounters);

        var result = builder.Build();

        Assert.Equal("running: auto disabled", result.Status);
        Assert.False(result.AutoEnabled);
        Assert.True(result.ApiReachable);
        Assert.Equal(2, result.Folders.Incoming.Files.Length);
        Assert.Contains("a.jpg", result.Folders.Incoming.Files);
        Assert.Contains("b.png", result.Folders.Incoming.Files);
        Assert.Single(result.Folders.Compressing.Files);
        Assert.Equal("c.png", result.Folders.Compressing.Files[0]);
        Assert.Empty(result.Folders.Uploadable.Files);
        Assert.Equal(0, result.CompressionRetryConsecutiveFailures);
        Assert.Equal(0, result.UploadStagingRetryConsecutiveFailures);
        Assert.Equal(0, result.UploadRetryConsecutiveFailures);
        Assert.Equal(0, result.ProductUpdateConsecutiveFailures);
    }

    [Fact]
    public void Build_ReadsProductUpdateJsonFiles_IntoPendingFailedDeadLetter()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var config = CreateConfig(basePath);
        Directory.CreateDirectory(basePath);

        var pendingPath = Path.Combine(basePath, config.PendingProductUpdatesFileName);
        var failedPath = Path.Combine(basePath, config.FailedProductUpdatesFileName);
        var deadLetterPath = Path.Combine(basePath, config.DeadLetterProductUpdatesFileName);

        File.WriteAllText(pendingPath, JsonSerializer.Serialize(["key1", "key2"], SharedJsonSerializerContext.Default.ListString));
        File.WriteAllText(failedPath, JsonSerializer.Serialize(["key3"], SharedJsonSerializerContext.Default.ListString));
        File.WriteAllText(deadLetterPath, JsonSerializer.Serialize(["key4", "key5"], SharedJsonSerializerContext.Default.ListString));

        var controller = new ProcessingControllerService();
        controller.StopAuto();
        var networkHealth = new FakeNetworkHealthService();
        networkHealth.SetApiReachable(false);
        var failureCounters = new FakeStatusFailureCounters(1, 2, 4, 3);

        var builder = new StatusBuilder(
            config,
            controller,
            NullLogger<StatusBuilder>.Instance,
            networkHealth,
            failureCounters);

        var result = builder.Build();

        Assert.Equal(2, result.PendingProductUpdateKeys.Length);
        Assert.Contains("key1", result.PendingProductUpdateKeys);
        Assert.Contains("key2", result.PendingProductUpdateKeys);
        Assert.Single(result.FailedProductUpdateKeys);
        Assert.Equal("key3", result.FailedProductUpdateKeys[0]);
        Assert.Equal(2, result.DeadLetterProductUpdateKeys.Length);
        Assert.Contains("key4", result.DeadLetterProductUpdateKeys);
        Assert.Contains("key5", result.DeadLetterProductUpdateKeys);
        Assert.False(result.ApiReachable);
        Assert.Equal(1, result.CompressionRetryConsecutiveFailures);
        Assert.Equal(2, result.UploadStagingRetryConsecutiveFailures);
        Assert.Equal(4, result.UploadRetryConsecutiveFailures);
        Assert.Equal(3, result.ProductUpdateConsecutiveFailures);
    }

    [Fact]
    public void Build_WhenAutoEnabled_ReturnsAutoEnabledStatus()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var config = CreateConfig(basePath);
        Directory.CreateDirectory(basePath);

        var controller = new ProcessingControllerService();
        controller.StartAuto();
        var networkHealth = new FakeNetworkHealthService();
        networkHealth.SetApiReachable(true);
        var failureCounters = new FakeStatusFailureCounters(0, 0, 0, 0);

        var builder = new StatusBuilder(
            config,
            controller,
            NullLogger<StatusBuilder>.Instance,
            networkHealth,
            failureCounters);

        var result = builder.Build();

        Assert.Equal("running: auto enabled", result.Status);
        Assert.True(result.AutoEnabled);
    }
}
