using System.Text.Json;
using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using ImageDealer.IntegrationTests.Fakes;
using ImageDealer.IntegrationTests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ImageDealer.IntegrationTests;

public class BatchedProductImageUpdateServiceIntegrationTests
{
    private static (BatchedProductImageUpdateService Service, FakeProductImageUpdateService UpdateService, FakeNetworkHealthService Network, string BasePath, ImageDealerConfiguration Options)
        CreateService(ImageDealerConfiguration? optionsOverride = null)
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = optionsOverride ?? ImageDealerTestConfig.CreateDefaultOptions(basePath);

        Directory.CreateDirectory(basePath);

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddDebug());
        services.AddSingleton(options);
        services.AddSingleton<IProductUpdateKeyStore, ProductUpdateKeyStore>();
        var provider = services.BuildServiceProvider();

        var logger = provider.GetRequiredService<ILogger<BatchedProductImageUpdateService>>();
        var keyStore = provider.GetRequiredService<IProductUpdateKeyStore>();
        var updateService = new FakeProductImageUpdateService();
        var network = new FakeNetworkHealthService { };
        network.SetApiReachable(true);

        var statusNotifier = new StatusUpdateNotifier();
        var service = new BatchedProductImageUpdateService(options, logger, keyStore, updateService, network, statusNotifier);
        return (service, updateService, network, basePath, options);
    }

    [Fact]
    public async Task StartupReplay_ReprocessesPendingAndFailedKeys()
    {
        var (service, updateService, _, basePath, options) = CreateService();

        var keys = new List<string> { "p1", "p2" };

        var pendingPath = Path.Combine(basePath, options.PendingProductUpdatesFileName);
        var failedPath = Path.Combine(basePath, options.FailedProductUpdatesFileName);

        Directory.CreateDirectory(basePath);
        await File.WriteAllTextAsync(pendingPath, JsonSerializer.Serialize(keys));
        await File.WriteAllTextAsync(failedPath, JsonSerializer.Serialize(keys));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await service.StartAsync(cts.Token);

        await Task.Delay(500, cts.Token);
        cts.Cancel();
        try { await service.StopAsync(CancellationToken.None); }
        catch (OperationCanceledException) { }

        Assert.InRange(updateService.Batches.Count, 1, int.MaxValue);
        Assert.DoesNotContain(updateService.Batches, b => b.Count == 0);

        Assert.False(File.Exists(pendingPath));
        Assert.False(File.Exists(failedPath));
    }

    [Fact]
    public async Task LifetimeDeadLettering_MovesKeysToDeadLetterAfterMaxAttempts()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        options.ProductUpdateMaxRetries = 0;
        options.ProductUpdateMaxLifetimeAttempts = 2;

        var (service, updateService, _, _, _) = CreateService(options);
        updateService.CurrentMode = FakeProductImageUpdateService.Mode.TransientFailure;

        var pendingPath = Path.Combine(basePath, options.PendingProductUpdatesFileName);
        var attemptsPath = Path.Combine(basePath, options.ProductUpdateAttemptsFileName);
        var deadLetterPath = Path.Combine(basePath, options.DeadLetterProductUpdatesFileName);

        var keys = new List<string> { "k1" };
        Directory.CreateDirectory(basePath);
        await File.WriteAllTextAsync(pendingPath, JsonSerializer.Serialize(keys));
        await File.WriteAllTextAsync(attemptsPath, JsonSerializer.Serialize(new Dictionary<string, int> { ["k1"] = 1 }));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await service.StartAsync(cts.Token);
        await Task.Delay(1000, cts.Token);
        cts.Cancel();
        try { await service.StopAsync(CancellationToken.None); }
        catch (OperationCanceledException) { }

        Assert.True(File.Exists(deadLetterPath));
        var deadJson = await File.ReadAllTextAsync(deadLetterPath);
        var deadDict = JsonSerializer.Deserialize<Dictionary<string, string>>(deadJson) ?? new();
        Assert.Contains("k1", deadDict.Keys);
    }

    [Fact]
    public async Task NetworkFlapping_DoesNotProcessWhileOffline()
    {
        var (service, updateService, network, basePath, options) = CreateService();
        network.SetApiReachable(false);

        var keys = new List<string> { "k1", "k2" };
        var pendingPath = Path.Combine(basePath, options.PendingProductUpdatesFileName);

        Directory.CreateDirectory(basePath);
        await File.WriteAllTextAsync(pendingPath, JsonSerializer.Serialize(keys));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await service.StartAsync(cts.Token);

        await Task.Delay(1000, cts.Token);
        cts.Cancel();

        try { await service.StopAsync(CancellationToken.None); }
        catch (OperationCanceledException) { }

        Assert.Empty(updateService.Batches);
    }
}

