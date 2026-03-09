using ImageDealer.Models;
using ImageDealer.Services.BackgroundServices;
using Microsoft.Extensions.Logging;
using Shared.Contracts.Responses;
using Shared.Serialization;
using System.Text.Json;

namespace ImageDealer.Services;

/// <summary>
/// Builds the full status response (folders, network, retry counters, product update keys)
/// for the named pipe protocol. Aggregates data from configuration, file system, and services.
/// </summary>
public interface IStatusBuilder
{
    /// <summary>
    /// Builds the current status response for the UI.
    /// </summary>
    StatusResponse Build();
}

/// <summary>
/// Aggregates folder contents, JSON product-update files, network health, and retry
/// counters into a StatusResponse for the named pipe protocol.
/// </summary>
public sealed class StatusBuilder : IStatusBuilder
{
    private readonly ImageDealerConfiguration _options;
    private readonly IProcessingController _processingController;
    private readonly ILogger<StatusBuilder> _logger;
    private readonly INetworkHealthService _networkHealth;
    private readonly IStatusFailureCounters _failureCounters;

    /// <summary>Creates the status builder with configuration and service dependencies.</summary>
    public StatusBuilder(
        ImageDealerConfiguration options,
        IProcessingController processingController,
        ILogger<StatusBuilder> logger,
        INetworkHealthService networkHealth,
        IStatusFailureCounters failureCounters)
    {
        _options = options;
        _processingController = processingController;
        _logger = logger;
        _networkHealth = networkHealth;
        _failureCounters = failureCounters;
    }

    /// <summary>
    /// Builds the full status response for the UI.
    /// </summary>
    public StatusResponse Build()
    {
        var extensions = ImageDealerConstants.SupportedImageExtensionsForStatus;

        string[] GetFiles(string folder)
        {
            var path = Path.Combine(_options.BasePath, folder);
            if (!Directory.Exists(path)) return Array.Empty<string>();

            try
            {
                return Directory.GetFiles(path, "*.*", SearchOption.AllDirectories)
                    .Where(f => extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .Select(Path.GetFileName)
                    .OrderBy(n => n)
                    .ToArray()!;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error reading files from '{Folder}'", folder);
                return Array.Empty<string>();
            }
        }

        var compressionFailedFolder = _options.CompressionFailedFolder;
        var uploadFailedFolder = _options.UploadFailedFolder;
        var uploadStagingFailedFolder = string.IsNullOrWhiteSpace(_options.UploadStagingFailedFolder)
            ? uploadFailedFolder
            : _options.UploadStagingFailedFolder;

        var pendingProductUpdateKeys = ReadProductUpdateKeys(Path.Combine(_options.BasePath, _options.PendingProductUpdatesFileName));
        var failedProductUpdateKeys = ReadProductUpdateKeys(Path.Combine(_options.BasePath, _options.FailedProductUpdatesFileName));
        var deadLetterProductUpdateKeys = ReadProductUpdateKeys(Path.Combine(_options.BasePath, _options.DeadLetterProductUpdatesFileName));

        return new StatusResponse
        {
            Status = _processingController.IsAutoEnabled ? "running: auto enabled" : "running: auto disabled",
            AutoEnabled = _processingController.IsAutoEnabled,
            Folders = new FolderGroup
            {
                Incoming = new FolderFiles { Files = GetFiles(_options.IncomingFolder) },
                Compressing = new FolderFiles { Files = GetFiles(_options.CompressingFolder) },
                Uploadable = new FolderFiles { Files = GetFiles(_options.UploadableFolder) },
                CompressionFailed = new FolderFiles { Files = GetFiles(compressionFailedFolder) },
                UploadFailed = new FolderFiles { Files = GetFiles(uploadFailedFolder) },
                UploadStagingFailed = new FolderFiles { Files = GetFiles(uploadStagingFailedFolder) }
            },
            NetworkOnline = _networkHealth.IsOnline,
            LastNetworkCheckUtc = _networkHealth.LastCheckUtc,
            PendingProductUpdateKeys = pendingProductUpdateKeys,
            FailedProductUpdateKeys = failedProductUpdateKeys,
            DeadLetterProductUpdateKeys = deadLetterProductUpdateKeys,
            CompressionRetryConsecutiveFailures = _failureCounters.CompressionRetryFailures,
            ProductUpdateConsecutiveFailures = _failureCounters.ProductUpdateFailures,
            UploadStagingRetryConsecutiveFailures = _failureCounters.UploadStagingRetryFailures,
            UploadRetryConsecutiveFailures = _failureCounters.UploadRetryFailures
        };
    }

    private string[] ReadProductUpdateKeys(string path)
    {
        const int maxAttempts = 3;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                if (!File.Exists(path))
                    return Array.Empty<string>();

                var json = File.ReadAllText(path);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.ValueKind == JsonValueKind.Object)
                    return root.EnumerateObject().Select(p => p.Name).ToArray();
                if (root.ValueKind == JsonValueKind.Array)
                    return JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.StringArray)
                           ?? Array.Empty<string>();

                return Array.Empty<string>();
            }
            catch (IOException ex) when (attempt < maxAttempts)
            {
                _logger.LogDebug(ex,
                    "Transient IO error reading product update keys from {Path} (attempt {Attempt})",
                    path, attempt);
                Thread.Sleep(10 * attempt);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error reading product update keys from {Path}", path);
                return Array.Empty<string>();
            }
        }

        return Array.Empty<string>();
    }
}
