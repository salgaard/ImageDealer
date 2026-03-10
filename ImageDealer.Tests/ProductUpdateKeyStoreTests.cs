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

    [Fact]
    public async Task GetFailedKeysAsync_WhenFileCorrupted_ReturnsEmptyAndRepairsFile()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var store = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);

        var failedPath = Path.Combine(basePath, options.FailedProductUpdatesFileName);
        await File.WriteAllBytesAsync(failedPath, [0x00, 0x00, 0x5B]); // null bytes + '[' - invalid JSON start

        var keys = await store.GetFailedKeysAsync();
        Assert.Empty(keys);

        var repairedContent = await File.ReadAllTextAsync(failedPath, new System.Text.UTF8Encoding(false));
        Assert.Equal("[]", repairedContent);
    }

    [Fact]
    public async Task GetPendingKeysAsync_WhenFileCorrupted_ReturnsEmptyAndRepairsFile()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var store = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);

        var pendingPath = Path.Combine(basePath, options.PendingProductUpdatesFileName);
        await File.WriteAllBytesAsync(pendingPath, [0x00, 0x00, 0x5B]);

        var keys = await store.GetPendingKeysAsync();
        Assert.Empty(keys);

        var repairedContent = await File.ReadAllTextAsync(pendingPath, new System.Text.UTF8Encoding(false));
        Assert.Equal("[]", repairedContent);
    }

    [Fact]
    public async Task GetDeadLetterKeysAsync_WhenFileCorrupted_ReturnsEmptyAndRepairsFile()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var store = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);

        var deadLetterPath = Path.Combine(basePath, options.DeadLetterProductUpdatesFileName);
        await File.WriteAllTextAsync(deadLetterPath, "corrupt {{{");

        var keys = await store.GetDeadLetterKeysAsync();
        Assert.Empty(keys);

        var repairedContent = await File.ReadAllTextAsync(deadLetterPath, new System.Text.UTF8Encoding(false));
        Assert.Equal("{}", repairedContent);
    }

    [Fact]
    public async Task GetPendingKeysAsync_WhenFileHasUtf16Encoding_ReadsCorrectly()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        var store = new ProductUpdateKeyStore(options, NullLogger<ProductUpdateKeyStore>.Instance);

        var pendingPath = Path.Combine(basePath, options.PendingProductUpdatesFileName);
        File.WriteAllText(pendingPath, """["utf16key1","utf16key2"]""", System.Text.Encoding.Unicode);

        var keys = await store.GetPendingKeysAsync();
        Assert.Equal(2, keys.Count);
        Assert.Contains("utf16key1", keys);
        Assert.Contains("utf16key2", keys);
    }
}
