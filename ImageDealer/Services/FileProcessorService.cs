using ImageDealer.Helpers;
using ImageDealer.Models;
using ImageDealer.Services.BackgroundServices;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

#pragma warning disable CA1416

namespace ImageDealer.Services;

/// <summary>
/// Orchestrates the full pipeline for a batch of images: compression, S3 upload,
/// and product updates.
/// </summary>
public interface IFileProcessorService
{
    /// <summary>Returns the next batch of image files from the folder, ordered by creation time.</summary>
    IReadOnlyList<FileInfo> GetNextBatch(int batchSize, string filePath);

    /// <summary>Compresses a batch of images and moves them to uploadable or failure folders.</summary>
    Task CompressBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);

    /// <summary>Uploads a batch of images to S3 and enqueues product updates.</summary>
    Task UploadBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);
}

/// <summary>
/// Core orchestration service that compresses batches from the compressing folder,
/// uploads to S3, enqueues product updates, moves files to success/failure folders,
/// and notifies the UI; coordinates concurrency and optional performance logging.
/// </summary>
public sealed class FileProcessorService : IFileProcessorService
{
    private readonly ImageDealerConfiguration _options;
    private readonly IImageCompressionService _compressionService;
    private readonly IS3UploadService _uploadService;
    private readonly ILogger<FileProcessorService> _logger;
    private readonly SemaphoreSlim _compressionSemaphore;
    private readonly SemaphoreSlim _uploadSemaphore;
    private readonly IStatusUpdateNotifier _statusNotifier;
    private readonly IProductImageUpdateQueue _updateQueue;

    /// <summary>Initializes the file processor with configuration and dependencies.</summary>
    public FileProcessorService(
        ImageDealerConfiguration options,
        IImageCompressionService compressionService,
        IS3UploadService uploadService,
        ILogger<FileProcessorService> logger,
        IStatusUpdateNotifier statusUpdateNotifier,
        IProductImageUpdateQueue updateQueue)
    {
        _options = options;
        _compressionService = compressionService;
        _uploadService = uploadService;
        _logger = logger;

        _compressionSemaphore = new SemaphoreSlim(options.MaxConcurrentCompressions, options.MaxConcurrentCompressions);
        _uploadSemaphore = new SemaphoreSlim(options.MaxConcurrentUploads, options.MaxConcurrentUploads);
        _statusNotifier = statusUpdateNotifier;
        _updateQueue = updateQueue;
    }

    /// <summary>
    /// Returns the next batch of image files from the folder, ordered by creation time, excluding files still being written.
    /// </summary>
    public IReadOnlyList<FileInfo> GetNextBatch(int batchSize, string folderPath)
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize), batchSize, "Batch size must be greater than zero.");
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        var path = Path.Combine(_options.BasePath, folderPath);
        if (!Directory.Exists(path))
            return Array.Empty<FileInfo>();

        var imageExtensions = ImageDealerConstants.SupportedImageExtensions;

        var files = new DirectoryInfo(path)
            .GetFiles("*.*", SearchOption.AllDirectories)
            .Where(f =>
                imageExtensions.Contains(f.Extension.ToLowerInvariant()) &&
                IsFileReady(f.FullName, _logger))
            .OrderBy(f => f.CreationTimeUtc)
            .Take(batchSize)
            .ToList();

        return files;
    }

    /// <summary>
    /// Returns true if the file can be opened for read-write with exclusive access (not locked by another process).
    /// Uses FileShare.None to detect files still being written by another process.
    /// </summary>
    private static bool IsFileReady(string filePath, ILogger? logger = null)
    {
        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None);
            return true;
        }
        catch (IOException ex)
        {
            logger?.LogDebug(ex, "File not ready (locked or inaccessible): {Path}", filePath);
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            logger?.LogDebug(ex, "File not ready (access denied): {Path}", filePath);
            return false;
        }
    }

    /// <summary>
    /// Attempts to move a file with retries and backoff; returns true on success.
    /// </summary>
    private static async Task<bool> TryMoveFileAsync(
        string source,
        string destination,
        CancellationToken ct,
        ILogger? logger = null,
        int maxAttempts = 5,
        int delayMs = 200)
    {
        for (int i = 0; i < maxAttempts; i++)
        {
            try
            {
                bool overwrite = File.Exists(destination) && File.Exists(source);
                File.Move(source, destination, overwrite: overwrite);
                return true;
            }
            catch (IOException) when (i < maxAttempts - 1)
            {
                await Task.Delay(delayMs * (i + 1), ct);
            }
            catch (UnauthorizedAccessException) when (i < maxAttempts - 1)
            {
                await Task.Delay(delayMs * (i + 1), ct);
            }
            catch (IOException ex)
            {
                logger?.LogDebug(ex, "Move failed (IOException): {Source} -> {Destination}", source, destination);
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                logger?.LogDebug(ex, "Move failed (UnauthorizedAccessException): {Source} -> {Destination}", source, destination);
                return false;
            }
        }

        logger?.LogDebug("Move failed after {Attempts} attempts: {Source} -> {Destination}", maxAttempts, source, destination);
        return false;
    }

    /// <summary>
    /// Handles the case when moving a compressed file to uploadable fails; returns (succeededDelta, failedDelta) for Interlocked.Add.
    /// </summary>
    private (int succeededDelta, int failedDelta) HandleCompressedFileMoveFailure(
        string originalFileName,
        string compressedFilePath,
        string uploadableFilePath,
        string uploadStagingFailedPath,
        string compressedFileName)
    {
        var sourceExists = File.Exists(compressedFilePath);
        var destExists = File.Exists(uploadableFilePath);

        // Case 1: Source missing but dest exists — move likely succeeded, treat as success
        if (!sourceExists && destExists)
        {
            _logger.LogWarning(
                "Move from compressed to uploadable reported failure for {File}, but source '{Source}' is missing and destination '{Destination}' exists. Treating as succeeded.",
                originalFileName,
                compressedFilePath,
                uploadableFilePath);
            return (0, 0);
        }

        // Case 2: Both missing — possible external delete, count as failed
        if (!sourceExists && !destExists)
        {
            _logger.LogError(
                "Compressed file {File} is missing from '{Source}' and not found in uploadable '{Destination}' after move failure. Possible external delete.",
                originalFileName,
                compressedFilePath,
                uploadableFilePath);
            return (-1, 1);
        }

        // Case 3: Source exists — move to upload staging failed for retry
        var compressedFailedPath = Path.Combine(uploadStagingFailedPath, compressedFileName);
        try
        {
            File.Move(compressedFilePath, compressedFailedPath, overwrite: true);
            _logger.LogWarning(
                "Could not move compressed file {File} from '{Source}' to uploadable '{Destination}' after retries — moved compressed file to upload staging failed '{FailedPath}'",
                originalFileName,
                compressedFilePath,
                uploadableFilePath,
                compressedFailedPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to move compressed file {File} from '{Source}' to compression failed '{FailedPath}' after upload staging failure",
                originalFileName,
                compressedFilePath,
                compressedFailedPath);
        }

        return (-1, 1);
    }

    /// <summary>
    /// Compresses a batch of images from incoming to JPEG, moves to uploadable or failed, and notifies the UI.
    /// </summary>
    public async Task CompressBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken)
    {
        const string compressedExtension = ".jpg";

        var compressingPath = Path.Combine(_options.BasePath, _options.CompressingFolder);
        var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
        var uploadablePath = Path.Combine(_options.BasePath, _options.UploadableFolder);
        var failedPath = Path.Combine(
            _options.BasePath,
            _options.CompressionFailedFolder);
        var uploadStagingFailedPath = Path.Combine(
            _options.BasePath,
            string.IsNullOrWhiteSpace(_options.UploadStagingFailedFolder)
                ? _options.UploadFailedFolder
                : _options.UploadStagingFailedFolder);

        var batchSw = Stopwatch.StartNew();

        int succeeded = 0;
        int failed = 0;
        int skipped = 0;

        var parallelism = Math.Min(batch.Count, _options.MaxConcurrentCompressions);

        await Parallel.ForEachAsync(
            batch,
            new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken },
            async (file, ct) =>
            {
                var originalFileName = file.Name;
                var fileDir = Path.GetDirectoryName(file.FullName) ?? string.Empty;
                var iniPath = Path.Combine(fileDir, Path.GetFileNameWithoutExtension(originalFileName) + ".ini");

                var (lane, cavity) = IniSidecarParser.TryParse(iniPath, _logger);
                var parsed = NewImageFilenameParser.TryParse(originalFileName, _logger);

                if (parsed is null)
                {
                    _logger.LogWarning("Could not parse filename {File}, moving to compression failed", originalFileName);
                    var unparseableFailedPath = Path.Combine(failedPath, originalFileName);
                    try
                    {
                        if (file.Exists && IsFileReady(file.FullName, _logger))
                            File.Move(file.FullName, unparseableFailedPath, overwrite: true);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to move unparseable file {File} to compression failed", originalFileName);
                    }
                    Interlocked.Increment(ref failed);
                    return;
                }

                var (timestamp, cameraOrientation) = parsed.Value;
                var newBaseName = $"{timestamp}_{lane}_{cavity}_{cameraOrientation}";
                var newBmpName = newBaseName + ".bmp";

                var compressingFilePath = Path.Combine(compressingPath, newBmpName);
                var suffix = 0;
                while (File.Exists(compressingFilePath))
                {
                    suffix++;
                    newBmpName = $"{newBaseName}_{suffix}.bmp";
                    compressingFilePath = Path.Combine(compressingPath, newBmpName);
                }

                var compressedFileName = Path.GetFileNameWithoutExtension(newBmpName) + compressedExtension;
                var compressedFilePath = Path.Combine(compressedPath, compressedFileName);
                var uploadableFilePath = Path.Combine(uploadablePath, compressedFileName);
                var failedFilePath = Path.Combine(failedPath, newBmpName);

                try
                {
                    if (!file.Exists)
                    {
                        Interlocked.Increment(ref skipped);
                        return;
                    }

                    if (!IsFileReady(file.FullName))
                    {
                        Interlocked.Increment(ref skipped);
                        return;
                    }

                    if (!await TryMoveFileAsync(file.FullName, compressingFilePath, ct, _logger))
                    {
                        _logger.LogWarning(
                            "Could not move {File} from incoming to compressing after retries — moving to compression failed",
                            originalFileName);

                        if (File.Exists(file.FullName))
                        {
                            File.Move(file.FullName, failedFilePath, overwrite: true);
                        }

                        Interlocked.Increment(ref failed);
                        return;
                    }

                    try
                    {
                        if (File.Exists(iniPath))
                            File.Delete(iniPath);
                    }
                    catch (IOException ex)
                    {
                        _logger.LogDebug(ex, "Could not delete ini sidecar after processing {File}", originalFileName);
                    }

                    _statusNotifier.RequestStatusUpdateIfNeeded();

                    bool success = await _compressionService.CompressToJpegAsync(
                        compressingFilePath,
                        compressedFilePath,
                        _options.CompressionQuality,
                        _options.TransparencyBackground,
                        ct);

                    if (!success)
                    {
                        _logger.LogWarning("Compression failed for {File}, moved to failed", newBmpName);
                        File.Move(compressingFilePath, failedFilePath, overwrite: true);
                        Interlocked.Increment(ref failed);
                        return;
                    }

                    File.Delete(compressingFilePath);
                    Interlocked.Increment(ref succeeded);

                if (!await TryMoveFileAsync(compressedFilePath, uploadableFilePath, ct, _logger))
                {
                    var (succeededDelta, failedDelta) = HandleCompressedFileMoveFailure(
                        compressedFileName,
                        compressedFilePath,
                        uploadableFilePath,
                        uploadStagingFailedPath,
                        compressedFileName);
                    Interlocked.Add(ref succeeded, succeededDelta);
                    Interlocked.Add(ref failed, failedDelta);
                }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Error compressing {FileName}", newBmpName);
                    if (File.Exists(compressingFilePath))
                        File.Move(compressingFilePath, failedFilePath, overwrite: true);
                    Interlocked.Increment(ref failed);
                }
                finally
                {
                    _statusNotifier.RequestStatusUpdateIfNeeded();
                }
            });

        batchSw.Stop();

        _logger.LogInformation(
            "[Compression] Batch done — {Ok} ok / {Fail} fail / {Skip} skip in {Ms} ms",
            succeeded, failed, skipped, batchSw.ElapsedMilliseconds);
    }

    /// <summary>
    /// Uploads a batch of compressed images to S3, enqueues product updates, and moves files to success/failed folders.
    /// </summary>
    public async Task UploadBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken)
    {
        var failedPath = Path.Combine(
            _options.BasePath,
            _options.UploadFailedFolder);
        var parallelism = Math.Min(batch.Count, _options.MaxConcurrentUploads);

        var batchSw = Stopwatch.StartNew();
        int succeeded = 0;
        int failed = 0;
        long totalBytes = 0;

        await Parallel.ForEachAsync(
            batch,
            new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken },
            async (file, ct) =>
            {
                if (!file.Exists) return;

                var fileName = file.Name;
                var filePath = file.FullName;
                var fileBytes = file.Length;
                var uploadResult = new UploadResult { Success = false };
                int retryCount = 0;

                try
                {
                    while (!uploadResult.Success && retryCount < _options.MaxRetryAttempts)
                    {
                        uploadResult = await _uploadService.UploadImageAsync(filePath, fileName, ct);

                        if (!uploadResult.Success)
                        {
                            retryCount++;
                            if (retryCount < _options.MaxRetryAttempts)
                            {
                                _logger.LogWarning("Upload retry {Retry}/{Max} for {File}",
                                    retryCount, _options.MaxRetryAttempts, fileName);
                                await Task.Delay(_options.UploadRetryDelayMs, ct);
                            }
                        }
                    }

                    if (uploadResult.Success)
                    {
                        Interlocked.Increment(ref succeeded);
                        Interlocked.Add(ref totalBytes, fileBytes);

                        await _updateQueue.EnqueueAsync(uploadResult.S3Key!, ct);
                        File.Delete(filePath);
                    }
                    else if (uploadResult.FailureReason == UploadFailureReason.NetworkUnavailable)
                    {
                        _logger.LogWarning(
                            "Network unavailable for {File} after {Max} retries — keeping in uploadable for retry",
                            fileName,
                            _options.MaxRetryAttempts);
                    }
                    else
                    {
                        Interlocked.Increment(ref failed);
                        _logger.LogError(
                            "Upload failed for {File} after {Max} retries with reason {Reason}",
                            fileName,
                            _options.MaxRetryAttempts,
                            uploadResult.FailureReason);
                        File.Move(filePath, Path.Combine(failedPath, fileName), overwrite: true);
                    }
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failed);
                    _logger.LogError(ex, "Unexpected error during upload of {File}", fileName);
                }
                finally
                {
                    _statusNotifier.RequestStatusUpdateIfNeeded();
                }
            });

        batchSw.Stop();

        _logger.LogInformation(
            "[Upload] Batch done — {Ok} ok / {Fail} fail in {Ms} ms ({MB:F2} MB @ {Speed:F2} MB/s)",
            succeeded,
            failed,
            batchSw.ElapsedMilliseconds,
            totalBytes / 1_048_576.0,
            batchSw.ElapsedMilliseconds > 0 ? totalBytes / 1_048_576.0 / (batchSw.ElapsedMilliseconds / 1000.0) : 0);
    }
}