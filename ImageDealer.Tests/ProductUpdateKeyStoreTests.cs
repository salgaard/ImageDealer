using ImageDealer.Services;
using ImageDealer.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImageDealer.Tests;

public class ProductUpdateKeyStoreTests
{
    [Fact]
    public async Task AddPendingKeysAsync_GetPendingKeysAsync_RemovePendingKeysAsync()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var store = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);

        await store.AddPendingKeysAsync(["key1", "key2"]);
        var pending = await store.GetPendingKeysAsync();
        Assert.Equal(2, pending.Count);
        Assert.Contains("key1", pending);
        Assert.Contains("key2", pending);

        await store.AddPendingKeysAsync(["key3", "key1"]);
        pending = await store.GetPendingKeysAsync();
        Assert.Equal(3, pending.Count);

        await store.RemovePendingKeysAsync(["key1"]);
        pending = await store.GetPendingKeysAsync();
        Assert.Equal(2, pending.Count);
        Assert.DoesNotContain("key1", pending);
    }

    [Fact]
    public async Task AddFailedKeysAsync_GetFailedKeysAsync_RemoveFailedKeysAsync()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var store = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);

        await store.AddFailedKeysAsync(["fail1", "fail2"]);
        var failed = await store.GetFailedKeysAsync();
        Assert.Equal(2, failed.Count);
        Assert.Contains("fail1", failed);
        Assert.Contains("fail2", failed);

        await store.RemoveFailedKeysAsync(["fail1"]);
        failed = await store.GetFailedKeysAsync();
        Assert.Single(failed);
        Assert.Equal("fail2", failed[0]);
    }

    [Fact]
    public async Task AddDeadLetterKeysAsync_RemoveDeadLetterKeysAsync()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var store = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);

        await store.AddDeadLetterKeysAsync(["dead1", "dead2"]);
        await store.RemoveDeadLetterKeysAsync(["dead1"]);

        var deadLetterPath = Path.Combine(basePath, options.DeadLetterProductUpdatesFileName);
        Assert.True(File.Exists(deadLetterPath));
        var content = await File.ReadAllTextAsync(deadLetterPath);
        Assert.Contains("dead2", content);
        Assert.DoesNotContain("dead1", content);
    }

    [Fact]
    public async Task GetDeadLetterKeysAsync_ReturnsKeysFromFile()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var store = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);

        await store.AddDeadLetterKeysAsync(["dl1", "dl2"]);
        var keys = await store.GetDeadLetterKeysAsync();
        Assert.Equal(2, keys.Count);
        Assert.Contains("dl1", keys);
        Assert.Contains("dl2", keys);
    }

    [Fact]
    public async Task GetDeadLetterKeysWithTimestampsAsync_KeysWithoutTimestamps_GetMinValue()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var store = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);

        var deadLetterPath = Path.Combine(basePath, options.DeadLetterProductUpdatesFileName);
        await File.WriteAllTextAsync(deadLetterPath, System.Text.Json.JsonSerializer.Serialize(new List<string> { "legacy1" }));

        var result = await store.GetDeadLetterKeysWithTimestampsAsync();
        Assert.Single(result);
        Assert.Equal("legacy1", result[0].Key);
        Assert.Equal(DateTime.MinValue, result[0].AddedUtc);
    }

    [Fact]
    public async Task IncrementAttemptsAndClassifyAsync_ClassifiesByMaxLifetimeAttempts()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        options.ProductUpdateMaxLifetimeAttempts = 3;
        var store = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);

        var (toRetry1, toDeadLetter1) = await store.IncrementAttemptsAndClassifyAsync(["key1", "key2"]);
        Assert.Equal(2, toRetry1.Count);
        Assert.Empty(toDeadLetter1);

        var (toRetry2, toDeadLetter2) = await store.IncrementAttemptsAndClassifyAsync(["key1", "key2"]);
        Assert.Equal(2, toRetry2.Count);
        Assert.Empty(toDeadLetter2);

        var (toRetry3, toDeadLetter3) = await store.IncrementAttemptsAndClassifyAsync(["key1", "key2"]);
        Assert.Empty(toRetry3);
        Assert.Equal(2, toDeadLetter3.Count);
        Assert.Contains("key1", toDeadLetter3);
        Assert.Contains("key2", toDeadLetter3);
    }

    [Fact]
    public async Task ResetAttemptsAsync_RemovesKeysFromAttemptsFile()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        options.ProductUpdateMaxLifetimeAttempts = 3;
        var store = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);

        await store.IncrementAttemptsAndClassifyAsync(["key1", "key2", "key3"]);
        await store.IncrementAttemptsAndClassifyAsync(["key1", "key2", "key3"]);
        await store.IncrementAttemptsAndClassifyAsync(["key1", "key2", "key3"]);

        await store.ResetAttemptsAsync(["key1", "key2"]);

        var (toRetry, toDeadLetter) = await store.IncrementAttemptsAndClassifyAsync(["key1", "key2", "key3"]);
        Assert.Equal(2, toRetry.Count);
        Assert.Contains("key1", toRetry);
        Assert.Contains("key2", toRetry);
        Assert.Single(toDeadLetter);
        Assert.Equal("key3", toDeadLetter[0]);
    }
}
