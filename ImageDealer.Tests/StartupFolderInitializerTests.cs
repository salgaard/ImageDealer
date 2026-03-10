using ImageDealer.Helpers;
using ImageDealer.Models;
using ImageDealer.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImageDealer.Tests;

public class StartupFolderInitializerTests
{
    [Fact]
    public void Initialize_WhenBasePathEmpty_Throws()
    {
        var config = new ImageDealerConfiguration { BasePath = "" };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            StartupFolderInitializer.Initialize(config, NullLogger.Instance));

        Assert.Contains("BasePath", ex.Message);
    }

    [Fact]
    public void Initialize_WhenBasePathWhitespace_Throws()
    {
        var config = new ImageDealerConfiguration { BasePath = "   " };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            StartupFolderInitializer.Initialize(config, NullLogger.Instance));

        Assert.Contains("BasePath", ex.Message);
    }

    [Fact]
    public void Initialize_CreatesAllRequiredFolders()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        var config = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        StartupFolderInitializer.Initialize(config, NullLogger.Instance);

        Assert.True(Directory.Exists(Path.Combine(basePath, config.IncomingFolder)));
        Assert.True(Directory.Exists(Path.Combine(basePath, config.CompressingFolder)));
        Assert.True(Directory.Exists(Path.Combine(basePath, config.CompressedFolder)));
        Assert.True(Directory.Exists(Path.Combine(basePath, config.UploadableFolder)));
        Assert.True(Directory.Exists(Path.Combine(basePath, config.CompressionFailedFolder)));
        Assert.True(Directory.Exists(Path.Combine(basePath, config.UploadFailedFolder)));
        Assert.True(Directory.Exists(Path.Combine(basePath, config.UploadStagingFailedFolder)));
    }

    [Fact]
    public void InitializeMetadataFiles_WhenFileDoesNotExist_CreatesWithCorrectContent()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var config = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        StartupFolderInitializer.InitializeMetadataFiles(config, NullLogger.Instance);

        var listFiles = new[] { config.PendingProductUpdatesFileName, config.FailedProductUpdatesFileName };
        foreach (var fileName in listFiles)
        {
            var path = Path.Combine(basePath, fileName);
            Assert.True(File.Exists(path));
            var content = File.ReadAllText(path);
            Assert.Equal("[]", content);
        }

        var dictFiles = new[]
        {
            config.ProductUpdateAttemptsFileName,
            config.DeadLetterProductUpdatesFileName,
            config.CompressionRetryMetadataFileName,
            config.UploadRetryMetadataFileName
        };
        foreach (var fileName in dictFiles)
        {
            var path = Path.Combine(basePath, fileName);
            Assert.True(File.Exists(path));
            var content = File.ReadAllText(path);
            Assert.Equal("{}", content);
        }
    }

    [Fact]
    public async Task InitializeMetadataFiles_WhenFileExists_DoesNotOverwrite()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var config = ImageDealerTestConfig.CreateDefaultOptions(basePath);

        var pendingPath = Path.Combine(basePath, config.PendingProductUpdatesFileName);
        await File.WriteAllTextAsync(pendingPath, """["existing-key"]""");

        StartupFolderInitializer.InitializeMetadataFiles(config, NullLogger.Instance);

        var content = await File.ReadAllTextAsync(pendingPath);
        Assert.Equal("""["existing-key"]""", content);
    }

    [Fact]
    public void InitializeMetadataFiles_WhenBasePathEmpty_DoesNotThrow()
    {
        var config = new ImageDealerConfiguration { BasePath = "" };

        var ex = Record.Exception(() =>
            StartupFolderInitializer.InitializeMetadataFiles(config, NullLogger.Instance));

        Assert.Null(ex);
    }
}
