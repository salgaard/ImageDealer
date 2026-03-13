using System.Reflection;
using System.Text.Json;
using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using ImageDealer.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImageDealer.Tests;

public class CompressionAndUploadRetryBackgroundServiceTests
{
    private static CompressionRetryBackgroundService CreateCompressionService(ImageDealerConfiguration options)
    {
        var controller = new ProcessingControllerService();
        var logger = NullLogger<CompressionRetryBackgroundService>.Instance;
        var statusNotifier = new StatusUpdateNotifier();
        return new CompressionRetryBackgroundService(options, controller, statusNotifier, logger);
    }

    private static UploadStagingRetryBackgroundService CreateUploadStagingService(ImageDealerConfiguration options)
    {
        var controller = new ProcessingControllerService();
        var logger = NullLogger<UploadStagingRetryBackgroundService>.Instance;
        var statusNotifier = new StatusUpdateNotifier();
        return new UploadStagingRetryBackgroundService(options, controller, statusNotifier, logger);
    }

    private static UploadRetryBackgroundService CreateUploadRetryService(ImageDealerConfiguration options)
    {
        var controller = new ProcessingControllerService();
        var logger = NullLogger<UploadRetryBackgroundService>.Instance;
        var statusNotifier = new StatusUpdateNotifier();
        return new UploadRetryBackgroundService(options, controller, statusNotifier, logger);
    }

    [Fact]
    public async Task CompressionRetry_HappyPath_MovesFilesAndUpdatesMetadata()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var failedPath = Path.Combine(basePath, options.CompressionFailedFolder);
        var incomingPath = Path.Combine(basePath, options.IncomingFolder);

        Directory.CreateDirectory(failedPath);
        Directory.CreateDirectory(incomingPath);

        var img1 = Path.Combine(failedPath, "20260310_123456_789_ok_0_front.jpg");
        var img2 = Path.Combine(failedPath, "20260310_123457_000_ok_0_back.png");
        var txt = Path.Combine(failedPath, "note.txt");

        await File.WriteAllTextAsync(img1, "x");
        await File.WriteAllTextAsync(img2, "x");
        await File.WriteAllTextAsync(txt, "x");

        var service = CreateCompressionService(options);

        var method = typeof(CompressionRetryBackgroundService)
            .GetMethod("RetryFailedCompressionFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        await (Task)method.Invoke(service, new object[] { CancellationToken.None })!;

        Assert.False(File.Exists(img1));
        Assert.False(File.Exists(img2));
        Assert.True(File.Exists(Path.Combine(incomingPath, "20260310_123456_789_ok_0_front.jpg")));
        Assert.True(File.Exists(Path.Combine(incomingPath, "20260310_123457_000_ok_0_back.png")));

        Assert.True(File.Exists(Path.Combine(basePath, options.CompressionRetryMetadataFileName)));
        var json = await File.ReadAllTextAsync(Path.Combine(basePath, options.CompressionRetryMetadataFileName));
        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var parsed = JsonSerializer.Deserialize<Dictionary<string, RetryEntry>>(json, jsonOptions) ?? new();
        Assert.True(parsed.TryGetValue("20260310_123456_789_ok_0_front.jpg", out var aEntry));
        Assert.True(aEntry.Attempts >= 1);
    }

    [Fact]
    public async Task CompressionRetry_RespectsMaxRetryAttemptsPerFile()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var failedPath = Path.Combine(basePath, options.CompressionFailedFolder);
        var incomingPath = Path.Combine(basePath, options.IncomingFolder);

        Directory.CreateDirectory(failedPath);
        Directory.CreateDirectory(incomingPath);

        var img = Path.Combine(failedPath, "max.jpg");
        await File.WriteAllTextAsync(img, "x");

        var metadataPath = Path.Combine(basePath, options.CompressionRetryMetadataFileName);
        var existing = new Dictionary<string, RetryEntry>
        {
            ["max.jpg"] = new RetryEntry(3, DateTime.UtcNow)
        };
        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        await File.WriteAllTextAsync(metadataPath, JsonSerializer.Serialize(existing, jsonOptions));

        var service = CreateCompressionService(options);

        var loadMethod = typeof(CompressionRetryBackgroundService)
            .GetMethod("LoadMetadataAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(loadMethod);
        await (Task)loadMethod.Invoke(service, new object[] { CancellationToken.None })!;

        var retryMethod = typeof(CompressionRetryBackgroundService)
            .GetMethod("RetryFailedCompressionFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(retryMethod);
        await (Task)retryMethod.Invoke(service, new object[] { CancellationToken.None })!;

        Assert.True(File.Exists(img));
        Assert.False(File.Exists(Path.Combine(incomingPath, "max.jpg")));
    }

    [Fact]
    public async Task CompressionRetry_WhenCooldownExpired_ResetsAttemptsAndRetries()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var failedPath = Path.Combine(basePath, options.CompressionFailedFolder);
        var incomingPath = Path.Combine(basePath, options.IncomingFolder);

        Directory.CreateDirectory(failedPath);
        Directory.CreateDirectory(incomingPath);

        var img = Path.Combine(failedPath, "20260310_120000_000_ok_0_front.jpg");
        await File.WriteAllTextAsync(img, "x");

        var metadataPath = Path.Combine(basePath, options.CompressionRetryMetadataFileName);
        var oldTime = DateTime.UtcNow.AddSeconds(-options.CompressionRetryCooldownSeconds - 1);
        var existing = new Dictionary<string, RetryEntry>
        {
            ["20260310_120000_000_ok_0_front.jpg"] = new RetryEntry(3, oldTime)
        };
        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        await File.WriteAllTextAsync(metadataPath, JsonSerializer.Serialize(existing, jsonOptions));

        var service = CreateCompressionService(options);

        var loadMethod = typeof(CompressionRetryBackgroundService)
            .GetMethod("LoadMetadataAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(loadMethod);
        await (Task)loadMethod.Invoke(service, new object[] { CancellationToken.None })!;

        var retryMethod = typeof(CompressionRetryBackgroundService)
            .GetMethod("RetryFailedCompressionFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(retryMethod);
        await (Task)retryMethod.Invoke(service, new object[] { CancellationToken.None })!;

        Assert.False(File.Exists(img));
        Assert.True(File.Exists(Path.Combine(incomingPath, "20260310_120000_000_ok_0_front.jpg")));
    }

    [Fact]
    public async Task CompressionRetry_WhenMetadataCorrupted_LoadsEmptyAndStillRetriesFiles()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var failedPath = Path.Combine(basePath, options.CompressionFailedFolder);
        var incomingPath = Path.Combine(basePath, options.IncomingFolder);

        Directory.CreateDirectory(failedPath);
        Directory.CreateDirectory(incomingPath);

        var img = Path.Combine(failedPath, "20260310_123000_000_ok_0_front.jpg");
        await File.WriteAllTextAsync(img, "x");

        var metadataPath = Path.Combine(basePath, options.CompressionRetryMetadataFileName);
        await File.WriteAllTextAsync(metadataPath, "corrupt {{{");

        var service = CreateCompressionService(options);

        var loadMethod = typeof(CompressionRetryBackgroundService)
            .GetMethod("LoadMetadataAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(loadMethod);
        await (Task)loadMethod.Invoke(service, new object[] { CancellationToken.None })!;

        var retryMethod = typeof(CompressionRetryBackgroundService)
            .GetMethod("RetryFailedCompressionFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(retryMethod);
        await (Task)retryMethod.Invoke(service, new object[] { CancellationToken.None })!;

        Assert.False(File.Exists(img));
        Assert.True(File.Exists(Path.Combine(incomingPath, "20260310_123000_000_ok_0_front.jpg")));
    }

    [Fact]
    public async Task CompressionRetry_LoadsLegacyMetadataFormat()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var failedPath = Path.Combine(basePath, options.CompressionFailedFolder);
        var incomingPath = Path.Combine(basePath, options.IncomingFolder);

        Directory.CreateDirectory(failedPath);
        Directory.CreateDirectory(incomingPath);

        var img = Path.Combine(failedPath, "20260310_124000_000_ok_0_front.jpg");
        await File.WriteAllTextAsync(img, "x");

        var metadataPath = Path.Combine(basePath, options.CompressionRetryMetadataFileName);
        await File.WriteAllTextAsync(metadataPath, """{"20260310_124000_000_ok_0_front.jpg": 1}""");

        var service = CreateCompressionService(options);

        var loadMethod = typeof(CompressionRetryBackgroundService)
            .GetMethod("LoadMetadataAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(loadMethod);
        await (Task)loadMethod.Invoke(service, new object[] { CancellationToken.None })!;

        var retryMethod = typeof(CompressionRetryBackgroundService)
            .GetMethod("RetryFailedCompressionFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(retryMethod);
        await (Task)retryMethod.Invoke(service, new object[] { CancellationToken.None })!;

        Assert.False(File.Exists(img));
        Assert.True(File.Exists(Path.Combine(incomingPath, "20260310_124000_000_ok_0_front.jpg")));
        var json = await File.ReadAllTextAsync(metadataPath);
        Assert.Contains("attempts", json);
        Assert.Contains("lastRetryUtc", json);
    }

    [Fact]
    public async Task CompressionRetry_NoDirectories_DoesNothingAndDoesNotThrow()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var service = CreateCompressionService(options);

        var method = typeof(CompressionRetryBackgroundService)
            .GetMethod("RetryFailedCompressionFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        await (Task)method.Invoke(service, new object[] { CancellationToken.None })!;

        var metadataPath = Path.Combine(basePath, options.CompressionRetryMetadataFileName);
        Assert.False(File.Exists(metadataPath));
    }

    [Fact]
    public async Task UploadStagingRetry_UsesUploadStagingFolderWhenConfigured()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var sourcePath = Path.Combine(basePath, options.UploadStagingFailedFolder);
        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);

        Directory.CreateDirectory(sourcePath);
        Directory.CreateDirectory(uploadablePath);

        var img1 = Path.Combine(sourcePath, "u1.jpg");
        var txt = Path.Combine(sourcePath, "skip.txt");

        await File.WriteAllTextAsync(img1, "x");
        await File.WriteAllTextAsync(txt, "x");

        var service = CreateUploadStagingService(options);

        var method = typeof(UploadStagingRetryBackgroundService)
            .GetMethod("MoveUploadStagingFailedFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        await (Task)method.Invoke(service, new object[] { CancellationToken.None })!;

        Assert.False(File.Exists(img1));
        Assert.True(File.Exists(Path.Combine(uploadablePath, "u1.jpg")));
        Assert.True(File.Exists(txt));
    }

    [Fact]
    public async Task UploadStagingRetry_WhenStagingNotSet_Skips()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        options.UploadStagingFailedFolder = string.Empty;
        options.UploadFailedFolder = "upload-failed";

        var sourcePath = Path.Combine(basePath, options.UploadFailedFolder);
        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);

        Directory.CreateDirectory(sourcePath);
        Directory.CreateDirectory(uploadablePath);

        var img1 = Path.Combine(sourcePath, "from-upload-failed.jpg");
        await File.WriteAllTextAsync(img1, "x");

        var service = CreateUploadStagingService(options);

        var method = typeof(UploadStagingRetryBackgroundService)
            .GetMethod("MoveUploadStagingFailedFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        await (Task)method.Invoke(service, new object[] { CancellationToken.None })!;

        // When UploadStagingFailedFolder is empty, this service skips; UploadRetryBackgroundService handles upload-failed
        Assert.True(File.Exists(img1));
        Assert.False(File.Exists(Path.Combine(uploadablePath, "from-upload-failed.jpg")));
    }

    [Fact]
    public async Task UploadStagingRetry_MissingSourceOrDestinationFolders_NoMoves()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var sourcePath = Path.Combine(basePath, options.UploadStagingFailedFolder);
        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);

        // Only create source, not destination
        Directory.CreateDirectory(sourcePath);

        var img1 = Path.Combine(sourcePath, "u1.jpg");
        await File.WriteAllTextAsync(img1, "x");

        var service = CreateUploadStagingService(options);

        var method = typeof(UploadStagingRetryBackgroundService)
            .GetMethod("MoveUploadStagingFailedFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        await (Task)method.Invoke(service, new object[] { CancellationToken.None })!;

        Assert.True(File.Exists(img1));
        Assert.False(Directory.Exists(uploadablePath));
    }

    [Fact]
    public async Task UploadRetry_WhenMetadataCorrupted_LoadsEmptyAndStillRetriesFiles()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var failedPath = Path.Combine(basePath, options.UploadFailedFolder);
        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);

        Directory.CreateDirectory(failedPath);
        Directory.CreateDirectory(uploadablePath);

        var img = Path.Combine(failedPath, "corrupt-meta.jpg");
        await File.WriteAllTextAsync(img, "x");

        var metadataPath = Path.Combine(basePath, options.UploadRetryMetadataFileName);
        await File.WriteAllTextAsync(metadataPath, "corrupt {{{");

        var service = CreateUploadRetryService(options);

        var loadMethod = typeof(UploadRetryBackgroundService)
            .GetMethod("LoadMetadataAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(loadMethod);
        await (Task)loadMethod.Invoke(service, new object[] { CancellationToken.None })!;

        var retryMethod = typeof(UploadRetryBackgroundService)
            .GetMethod("RetryFailedUploadFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(retryMethod);
        await (Task)retryMethod.Invoke(service, new object[] { CancellationToken.None })!;

        Assert.False(File.Exists(img));
        Assert.True(File.Exists(Path.Combine(uploadablePath, "corrupt-meta.jpg")));
    }

    [Fact]
    public async Task UploadRetry_HappyPath_MovesFilesAndUpdatesMetadata()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var failedPath = Path.Combine(basePath, options.UploadFailedFolder);
        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);

        Directory.CreateDirectory(failedPath);
        Directory.CreateDirectory(uploadablePath);

        var img1 = Path.Combine(failedPath, "a.jpg");
        var img2 = Path.Combine(failedPath, "b.png");
        var txt = Path.Combine(failedPath, "note.txt");

        await File.WriteAllTextAsync(img1, "x");
        await File.WriteAllTextAsync(img2, "x");
        await File.WriteAllTextAsync(txt, "x");

        var service = CreateUploadRetryService(options);

        var method = typeof(UploadRetryBackgroundService)
            .GetMethod("RetryFailedUploadFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        await (Task)method.Invoke(service, new object[] { CancellationToken.None })!;

        Assert.False(File.Exists(img1));
        Assert.False(File.Exists(img2));
        Assert.True(File.Exists(Path.Combine(uploadablePath, "a.jpg")));
        Assert.True(File.Exists(Path.Combine(uploadablePath, "b.png")));

        Assert.True(File.Exists(Path.Combine(basePath, options.UploadRetryMetadataFileName)));
        var json = await File.ReadAllTextAsync(Path.Combine(basePath, options.UploadRetryMetadataFileName));
        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var parsed = JsonSerializer.Deserialize<Dictionary<string, RetryEntry>>(json, jsonOptions) ?? new();
        Assert.True(parsed.TryGetValue("a.jpg", out var aEntry));
        Assert.True(aEntry.Attempts >= 1);
    }

    [Fact]
    public async Task UploadRetry_RespectsMaxRetryAttemptsPerFile()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var failedPath = Path.Combine(basePath, options.UploadFailedFolder);
        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);

        Directory.CreateDirectory(failedPath);
        Directory.CreateDirectory(uploadablePath);

        var img = Path.Combine(failedPath, "max.jpg");
        await File.WriteAllTextAsync(img, "x");

        var metadataPath = Path.Combine(basePath, options.UploadRetryMetadataFileName);
        var existing = new Dictionary<string, RetryEntry>
        {
            ["max.jpg"] = new RetryEntry(3, DateTime.UtcNow)
        };
        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        await File.WriteAllTextAsync(metadataPath, JsonSerializer.Serialize(existing, jsonOptions));

        var service = CreateUploadRetryService(options);

        var loadMethod = typeof(UploadRetryBackgroundService)
            .GetMethod("LoadMetadataAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(loadMethod);
        await (Task)loadMethod.Invoke(service, new object[] { CancellationToken.None })!;

        var retryMethod = typeof(UploadRetryBackgroundService)
            .GetMethod("RetryFailedUploadFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(retryMethod);
        await (Task)retryMethod.Invoke(service, new object[] { CancellationToken.None })!;

        Assert.True(File.Exists(img));
        Assert.False(File.Exists(Path.Combine(uploadablePath, "max.jpg")));
    }

    [Fact]
    public async Task UploadRetry_WhenCooldownExpired_ResetsAttemptsAndRetries()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var failedPath = Path.Combine(basePath, options.UploadFailedFolder);
        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);

        Directory.CreateDirectory(failedPath);
        Directory.CreateDirectory(uploadablePath);

        var img = Path.Combine(failedPath, "cooldown.jpg");
        await File.WriteAllTextAsync(img, "x");

        var metadataPath = Path.Combine(basePath, options.UploadRetryMetadataFileName);
        var oldTime = DateTime.UtcNow.AddSeconds(-options.UploadRetryCooldownSeconds - 1);
        var existing = new Dictionary<string, RetryEntry>
        {
            ["cooldown.jpg"] = new RetryEntry(3, oldTime)
        };
        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        await File.WriteAllTextAsync(metadataPath, JsonSerializer.Serialize(existing, jsonOptions));

        var service = CreateUploadRetryService(options);

        var loadMethod = typeof(UploadRetryBackgroundService)
            .GetMethod("LoadMetadataAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(loadMethod);
        await (Task)loadMethod.Invoke(service, new object[] { CancellationToken.None })!;

        var retryMethod = typeof(UploadRetryBackgroundService)
            .GetMethod("RetryFailedUploadFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(retryMethod);
        await (Task)retryMethod.Invoke(service, new object[] { CancellationToken.None })!;

        Assert.False(File.Exists(img));
        Assert.True(File.Exists(Path.Combine(uploadablePath, "cooldown.jpg")));
    }

    [Fact]
    public async Task UploadRetry_WhenStagingFolderEmpty_StillProcessesUploadFailed()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);
        options.UploadStagingFailedFolder = string.Empty;

        var failedPath = Path.Combine(basePath, options.UploadFailedFolder);
        var uploadablePath = Path.Combine(basePath, options.UploadableFolder);

        Directory.CreateDirectory(failedPath);
        Directory.CreateDirectory(uploadablePath);

        var img = Path.Combine(failedPath, "retry.jpg");
        await File.WriteAllTextAsync(img, "x");

        var service = CreateUploadRetryService(options);

        var method = typeof(UploadRetryBackgroundService)
            .GetMethod("RetryFailedUploadFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        await (Task)method.Invoke(service, new object[] { CancellationToken.None })!;

        // When staging is empty, UploadRetry handles both staging and S3 failures from upload-failed
        Assert.False(File.Exists(img));
        Assert.True(File.Exists(Path.Combine(uploadablePath, "retry.jpg")));
    }

    [Fact]
    public async Task UploadRetry_NoDirectories_DoesNothingAndDoesNotThrow()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var options = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var service = CreateUploadRetryService(options);

        var method = typeof(UploadRetryBackgroundService)
            .GetMethod("RetryFailedUploadFilesOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        await (Task)method.Invoke(service, new object[] { CancellationToken.None })!;

        var metadataPath = Path.Combine(basePath, options.UploadRetryMetadataFileName);
        Assert.False(File.Exists(metadataPath));
    }
}

