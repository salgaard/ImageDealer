using System.Reflection;
using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using ImageDealer.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImageDealer.Tests;

public class DeadLetterRetryBackgroundServiceTests
{
    private sealed class FakeQueue : IProductImageUpdateQueue
    {
        public List<string> EnqueuedKeys { get; } = new();

        public ValueTask EnqueueAsync(string s3Key, CancellationToken cancellationToken = default)
        {
            EnqueuedKeys.Add(s3Key);
            return ValueTask.CompletedTask;
        }
    }

    private static DeadLetterRetryBackgroundService CreateService(
        ImageDealerConfiguration options,
        IProductUpdateKeyStore keyStore,
        IProductImageUpdateQueue queue,
        IProcessingController controller)
    {
        var logger = NullLogger<DeadLetterRetryBackgroundService>.Instance;
        var statusNotifier = new StatusUpdateNotifier();
        return new DeadLetterRetryBackgroundService(options, keyStore, queue, controller, statusNotifier, logger);
    }

    [Fact]
    public async Task DeadLetterRetry_WhenCooldownExpired_MovesKeysBackForRetry()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        options.ProductUpdateDeadLetterCooldownSeconds = 10;

        var keyStore = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);
        var queue = new FakeQueue();
        var controller = new ProcessingControllerService();
        controller.StartAuto();

        var oldTime = DateTime.UtcNow.AddSeconds(-15).ToString("o");
        var deadLetterPath = Path.Combine(basePath, options.DeadLetterProductUpdatesFileName);
        await File.WriteAllTextAsync(deadLetterPath, System.Text.Json.JsonSerializer.Serialize(
            new Dictionary<string, string> { ["key1"] = oldTime, ["key2"] = oldTime }));

        var service = CreateService(options, keyStore, queue, controller);

        var method = typeof(DeadLetterRetryBackgroundService)
            .GetMethod("RetryExpiredDeadLetterKeysOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        await (Task)method.Invoke(service, [CancellationToken.None])!;

        var deadLetter = await keyStore.GetDeadLetterKeysAsync();
        Assert.Empty(deadLetter);

        var failed = await keyStore.GetFailedKeysAsync();
        Assert.Equal(2, failed.Count);
        Assert.Contains("key1", failed);
        Assert.Contains("key2", failed);

        Assert.Equal(2, queue.EnqueuedKeys.Count);
        Assert.Contains("key1", queue.EnqueuedKeys);
        Assert.Contains("key2", queue.EnqueuedKeys);
    }

    [Fact]
    public async Task DeadLetterRetry_WhenCooldownNotExpired_SkipsKeys()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        options.ProductUpdateDeadLetterCooldownSeconds = 3600;

        var keyStore = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);
        var queue = new FakeQueue();
        var controller = new ProcessingControllerService();

        await keyStore.AddDeadLetterKeysAsync(["key1"]);

        var service = CreateService(options, keyStore, queue, controller);

        var method = typeof(DeadLetterRetryBackgroundService)
            .GetMethod("RetryExpiredDeadLetterKeysOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        await (Task)method.Invoke(service, [CancellationToken.None])!;

        var deadLetter = await keyStore.GetDeadLetterKeysAsync();
        Assert.Single(deadLetter);
        Assert.Equal("key1", deadLetter[0]);

        Assert.Empty(queue.EnqueuedKeys);
    }

    [Fact]
    public async Task DeadLetterRetry_WhenAutoDisabled_DoesNothing()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        options.ProductUpdateDeadLetterCooldownSeconds = 0;

        var keyStore = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);
        var queue = new FakeQueue();
        var controller = new ProcessingControllerService();
        controller.StopAuto();

        var oldTime = DateTime.UtcNow.AddSeconds(-15).ToString("o");
        var deadLetterPath = Path.Combine(basePath, options.DeadLetterProductUpdatesFileName);
        await File.WriteAllTextAsync(deadLetterPath, System.Text.Json.JsonSerializer.Serialize(
            new Dictionary<string, string> { ["key1"] = oldTime }));

        var service = CreateService(options, keyStore, queue, controller);

        var cts = new CancellationTokenSource();
        await service.StartAsync(cts.Token);
        await Task.Delay(250);
        cts.Cancel();
        await Task.Delay(100);

        Assert.Single(await keyStore.GetDeadLetterKeysAsync());
        Assert.Empty(queue.EnqueuedKeys);
    }
}
