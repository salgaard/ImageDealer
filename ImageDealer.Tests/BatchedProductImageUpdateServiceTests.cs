using System.Text.Json;
using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using ImageDealer.Tests.Fakes;
using ImageDealer.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Tests;

public class BatchedProductImageUpdateServiceTests
{
    private static (BatchedProductImageUpdateService Service, FakeProductImageUpdateService UpdateService, FakeNetworkHealthService Network, string BasePath, ImageDealerConfiguration Options)
        CreateService(ImageDealerConfiguration? optionsOverride = null)
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = optionsOverride ?? ImageDealerTestConfig.CreateDefaultOptions(basePath);

        Directory.CreateDirectory(basePath);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(options);
        services.AddSingleton<IProductUpdateKeyStore, ProductUpdateKeyStore>();
        var provider = services.BuildServiceProvider();

        var logger = provider.GetRequiredService<ILogger<BatchedProductImageUpdateService>>();
        var keyStore = provider.GetRequiredService<IProductUpdateKeyStore>();
        var updateService = new FakeProductImageUpdateService();
        var network = new FakeNetworkHealthService();

        var statusNotifier = new StatusUpdateNotifier();
        var service = new BatchedProductImageUpdateService(options, logger, keyStore, updateService, network, statusNotifier);
        return (service, updateService, network, basePath, options);
    }

    [Fact]
    public async Task FlushBatch_Success_RemovesKeysAndResetsAttemptsAndDeadLetters()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var optionsOverride = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        optionsOverride.ProductUpdateFlushIntervalMs = 10;
        var (service, updateService, _, _, options) = CreateService(optionsOverride);
        var keys = new List<string> { "k1", "k2" };

        var pendingPath = Path.Combine(options.BasePath, options.PendingProductUpdatesFileName);
        var failedPath = Path.Combine(options.BasePath, options.FailedProductUpdatesFileName);
        var attemptsPath = Path.Combine(options.BasePath, options.ProductUpdateAttemptsFileName);
        var deadLetterPath = Path.Combine(options.BasePath, options.DeadLetterProductUpdatesFileName);

        Directory.CreateDirectory(options.BasePath);
        await File.WriteAllTextAsync(pendingPath, JsonSerializer.Serialize(keys));
        await File.WriteAllTextAsync(failedPath, JsonSerializer.Serialize(keys));
        await File.WriteAllTextAsync(attemptsPath, JsonSerializer.Serialize(new Dictionary<string, int>
        {
            ["k1"] = 2,
            ["k2"] = 1
        }));
        await File.WriteAllTextAsync(deadLetterPath, JsonSerializer.Serialize(keys));

        await service.EnqueueAsync("k1");
        await service.EnqueueAsync("k2");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        _ = service.StartAsync(cts.Token);

        for (int i = 0; i < 50; i++)
        {
            await Task.Delay(50, cts.Token);
            if (!File.Exists(pendingPath)) break;
        }

        cts.Cancel();
        try { await service.StopAsync(CancellationToken.None); }
        catch (OperationCanceledException) { }

        Assert.False(File.Exists(pendingPath));
        Assert.False(File.Exists(failedPath));

        if (File.Exists(attemptsPath))
        {
            var attemptsJson = await File.ReadAllTextAsync(attemptsPath);
            var attempts = JsonSerializer.Deserialize<Dictionary<string, int>>(attemptsJson) ?? new();
            Assert.Empty(attempts);
        }

        Assert.False(File.Exists(deadLetterPath));
    }

    [Fact]
    public async Task FlushBatch_ValidationFailure_MovesToDeadLetterAndRemovesFromPendingAndFailed()
    {
        var (service, updateService, _, basePath, options) = CreateService();
        updateService.CurrentMode = FakeProductImageUpdateService.Mode.ValidationFailure;

        var keys = new List<string> { "k1" };
        var pendingPath = Path.Combine(basePath, options.PendingProductUpdatesFileName);
        var failedPath = Path.Combine(basePath, options.FailedProductUpdatesFileName);
        var attemptsPath = Path.Combine(basePath, options.ProductUpdateAttemptsFileName);
        var deadLetterPath = Path.Combine(basePath, options.DeadLetterProductUpdatesFileName);

        Directory.CreateDirectory(basePath);
        await File.WriteAllTextAsync(pendingPath, JsonSerializer.Serialize(keys));
        await File.WriteAllTextAsync(failedPath, JsonSerializer.Serialize(keys));

        await service.EnqueueAsync("k1");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        _ = service.StartAsync(cts.Token);
        await Task.Delay(200, cts.Token);

        cts.Cancel();
        try { await service.StopAsync(CancellationToken.None); }
        catch (OperationCanceledException) { }

        Assert.False(File.Exists(pendingPath));
        Assert.False(File.Exists(failedPath));

        Assert.True(File.Exists(deadLetterPath));
        var deadJson = await File.ReadAllTextAsync(deadLetterPath);
        var deadDict = JsonSerializer.Deserialize<Dictionary<string, string>>(deadJson) ?? new();
        Assert.Contains("k1", deadDict.Keys);

        Assert.True(File.Exists(attemptsPath));
        var attemptsJson = await File.ReadAllTextAsync(attemptsPath);
        var attempts = JsonSerializer.Deserialize<Dictionary<string, int>>(attemptsJson) ?? new();
        Assert.True(attempts.TryGetValue("k1", out var count));
        Assert.True(count >= 1);
    }

    [Fact]
    public async Task EnqueueAsync_DeduplicatesPendingKeysOnDisk()
    {
        var (service, _, _, basePath, options) = CreateService();
        var pendingPath = Path.Combine(basePath, options.PendingProductUpdatesFileName);

        await service.EnqueueAsync("dup-key");
        await service.EnqueueAsync("dup-key");

        Assert.True(File.Exists(pendingPath));
        var json = await File.ReadAllTextAsync(pendingPath);
        var keys = JsonSerializer.Deserialize<List<string>>(json) ?? new();

        Assert.Single(keys);
        Assert.Equal("dup-key", keys[0]);
    }

    [Fact]
    public async Task EnqueueAsync_MergesWithExistingPendingFile()
    {
        var (service, _, _, basePath, options) = CreateService();
        var pendingPath = Path.Combine(basePath, options.PendingProductUpdatesFileName);

        Directory.CreateDirectory(basePath);
        await File.WriteAllTextAsync(pendingPath, JsonSerializer.Serialize(new List<string> { "k1" }));

        await service.EnqueueAsync("k2");

        var json = await File.ReadAllTextAsync(pendingPath);
        var keys = (JsonSerializer.Deserialize<List<string>>(json) ?? new()).OrderBy(k => k).ToList();

        Assert.Equal(2, keys.Count);
        Assert.Equal(new[] { "k1", "k2" }, keys);
    }

    [Fact]
    public async Task StartupReload_WhenPendingAndFailedKeysOnDisk_ReEnqueuesAndProcesses()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var optionsOverride = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        optionsOverride.ProductUpdateFlushIntervalMs = 10;
        var (service, updateService, _, _, options) = CreateService(optionsOverride);

        var pendingPath = Path.Combine(basePath, options.PendingProductUpdatesFileName);
        var failedPath = Path.Combine(basePath, options.FailedProductUpdatesFileName);

        Directory.CreateDirectory(basePath);
        await File.WriteAllTextAsync(pendingPath, System.Text.Json.JsonSerializer.Serialize(new List<string> { "p1", "p2" }));
        await File.WriteAllTextAsync(failedPath, System.Text.Json.JsonSerializer.Serialize(new List<string> { "f1" }));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        _ = service.StartAsync(cts.Token);

        for (int i = 0; i < 100; i++)
        {
            await Task.Delay(50, cts.Token);
            if (updateService.Batches.Count > 0 && !File.Exists(pendingPath) && !File.Exists(failedPath))
                break;
        }

        cts.Cancel();
        try { await service.StopAsync(CancellationToken.None); }
        catch (OperationCanceledException) { }

        Assert.NotEmpty(updateService.Batches);
        var allKeys = updateService.Batches.SelectMany(b => b).ToHashSet();
        Assert.Contains("p1", allKeys);
        Assert.Contains("p2", allKeys);
        Assert.Contains("f1", allKeys);
    }

    [Fact]
    public async Task FlushBatch_WithExceptions_IncrementsConsecutiveFailures()
    {
        var (service, updateService, _, basePath, options) = CreateService();
        updateService.CurrentMode = FakeProductImageUpdateService.Mode.ThrowException;
        options.ProductUpdateMaxRetries = 1;
        options.MaxConsecutiveFailuresBeforeEscalation = 1;

        var pendingPath = Path.Combine(basePath, options.PendingProductUpdatesFileName);
        Directory.CreateDirectory(basePath);
        await File.WriteAllTextAsync(pendingPath, JsonSerializer.Serialize(new List<string> { "k1" }));

        await service.EnqueueAsync("k1");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        _ = service.StartAsync(cts.Token);
        await Task.Delay(200, cts.Token);

        cts.Cancel();
        try { await service.StopAsync(CancellationToken.None); }
        catch (OperationCanceledException) { }

        Assert.True(service.GetConsecutiveFailures() >= 1);
    }
}

