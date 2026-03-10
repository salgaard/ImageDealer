using System.Text;
using ImageDealer.Models;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Helpers;

/// <summary>
/// Creates required folders and optional metadata files at application startup
/// under the configured base path.
/// </summary>
public static class StartupFolderInitializer
{
    /// <summary>
    /// Creates the base path and all required pipeline folders. Treats all folders as required.
    /// Fails fast if BasePath is empty.
    /// </summary>
    public static void Initialize(ImageDealerConfiguration config, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(logger);
        var basePath = config.BasePath;
        if (string.IsNullOrWhiteSpace(basePath))
            throw new InvalidOperationException("ImageDealer:BasePath must be configured and non-empty.");

        Directory.CreateDirectory(basePath);
        Directory.CreateDirectory(Path.Combine(basePath, config.IncomingFolder));
        Directory.CreateDirectory(Path.Combine(basePath, config.CompressingFolder));
        Directory.CreateDirectory(Path.Combine(basePath, config.CompressedFolder));
        Directory.CreateDirectory(Path.Combine(basePath, config.UploadableFolder));

        var compressionFailedFolder = config.CompressionFailedFolder;
        var uploadFailedFolder = config.UploadFailedFolder;
        var uploadStagingFailedFolder = string.IsNullOrWhiteSpace(config.UploadStagingFailedFolder)
            ? uploadFailedFolder
            : config.UploadStagingFailedFolder;

        Directory.CreateDirectory(Path.Combine(basePath, compressionFailedFolder));
        Directory.CreateDirectory(Path.Combine(basePath, uploadFailedFolder));
        Directory.CreateDirectory(Path.Combine(basePath, uploadStagingFailedFolder));

        logger.LogInformation("Initialized folders at {BasePath}", basePath);
    }

    /// <summary>
    /// Creates empty JSON metadata files under the base path only when they do not exist,
    /// to avoid overwriting existing data.
    /// </summary>
    public static void InitializeMetadataFiles(ImageDealerConfiguration config, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(logger);
        var basePath = config.BasePath;
        if (string.IsNullOrWhiteSpace(basePath))
            return;

        var listFiles = new[]
        {
            config.PendingProductUpdatesFileName,
            config.FailedProductUpdatesFileName
        };

        var dictFiles = new[]
        {
            config.ProductUpdateAttemptsFileName,
            config.DeadLetterProductUpdatesFileName,
            config.CompressionRetryMetadataFileName,
            config.UploadRetryMetadataFileName
        };

        foreach (var fileName in listFiles)
        {
            if (string.IsNullOrWhiteSpace(fileName)) continue;
            var path = Path.Combine(basePath, fileName);
            if (!File.Exists(path))
            {
                File.WriteAllText(path, "[]", Encoding.UTF8);
                logger.LogDebug("Created empty metadata file {Path}", path);
            }
        }

        foreach (var fileName in dictFiles)
        {
            if (string.IsNullOrWhiteSpace(fileName)) continue;
            var path = Path.Combine(basePath, fileName);
            if (!File.Exists(path))
            {
                File.WriteAllText(path, "{}", Encoding.UTF8);
                logger.LogDebug("Created empty metadata file {Path}", path);
            }
        }
    }
}
