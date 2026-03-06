namespace ImageDealer.Services.BackgroundServices;

/// <summary>
/// Aggregates consecutive failure counts from compression retry, upload staging retry,
/// upload retry, and product update services for status reporting.
/// </summary>
public interface IStatusFailureCounters
{
    /// <summary>Number of consecutive failures in the compression retry loop.</summary>
    int CompressionRetryFailures { get; }

    /// <summary>Number of consecutive failures in the upload staging retry loop.</summary>
    int UploadStagingRetryFailures { get; }

    /// <summary>Number of consecutive failures in the upload retry loop.</summary>
    int UploadRetryFailures { get; }

    /// <summary>Number of consecutive failures in the product update batch service.</summary>
    int ProductUpdateFailures { get; }
}

/// <summary>
/// Implementation that reads failure counts from the four background services.
/// </summary>
public sealed class StatusFailureCounters : IStatusFailureCounters
{
    private readonly CompressionRetryBackgroundService? _compressionRetry;
    private readonly UploadStagingRetryBackgroundService? _uploadStagingRetry;
    private readonly UploadRetryBackgroundService? _uploadRetry;
    private readonly BatchedProductImageUpdateService? _productUpdate;

    /// <summary>Creates the aggregator with references to the four background services.</summary>
    public StatusFailureCounters(
        CompressionRetryBackgroundService? compressionRetry,
        UploadStagingRetryBackgroundService? uploadStagingRetry,
        UploadRetryBackgroundService? uploadRetry,
        BatchedProductImageUpdateService? productUpdate)
    {
        _compressionRetry = compressionRetry;
        _uploadStagingRetry = uploadStagingRetry;
        _uploadRetry = uploadRetry;
        _productUpdate = productUpdate;
    }

    public int CompressionRetryFailures => _compressionRetry?.GetConsecutiveFailures() ?? 0;
    public int UploadStagingRetryFailures => _uploadStagingRetry?.GetConsecutiveFailures() ?? 0;
    public int UploadRetryFailures => _uploadRetry?.GetConsecutiveFailures() ?? 0;
    public int ProductUpdateFailures => _productUpdate?.GetConsecutiveFailures() ?? 0;
}
