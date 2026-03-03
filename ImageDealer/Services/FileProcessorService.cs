using ImageDealer.Benchmarks;
using ImageDealer.Logging;
using ImageDealer.Models;
using ImageDealer.Monitoring;
using ImageDealer.Services.BackgroundServices;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;

#pragma warning disable CA1416

namespace ImageDealer.Services;

public interface IFileProcessorService
{
    void InitializeFolders();
    IReadOnlyList<FileInfo> GetNextBatch(int batchSize, string filePath);
    Task CompressBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);
    Task UploadBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);
    Task ProcessBatchWithAllFormatsTestAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);
    Task ProcessBatchForTestingWithoutUploadAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);
    Task UploadBatchForTestingAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);
    Task ProcessBatchForTestingAlgorithmWithoutUploadAsync(
        IReadOnlyList<FileInfo> batch,
        CancellationToken cancellationToken);

    Task ProcessBatchForTestingWithoutUploadNoParalellismAsync(
        IReadOnlyList<FileInfo> batch,
        CancellationToken cancellationToken);
}

public sealed class FileProcessorService : IFileProcessorService
{
    private readonly ImageDealerConfiguration _options;
    private readonly IImageCompressionService _compressionService;
    private readonly IS3UploadService _uploadService;
    private readonly ILogger<FileProcessorService> _logger;
    private readonly SemaphoreSlim _compressionSemaphore;
    private readonly SemaphoreSlim _uploadSemaphore;
    private readonly FileLogger _compressionLogger;
    private readonly FileLogger _uploadLogger;
    private readonly FileLogger _metricsLogger;
    private readonly FileLogger _compressionAlgorithmLogger;
    private readonly StatusUpdateNotifier _statusNotifier;
    private readonly IProductImageUpdateQueue _updateQueue;
    private readonly SystemMetricsCollector _metricsCollector;

    public FileProcessorService(
        ImageDealerConfiguration options,
        IImageCompressionService compressionService,
        IS3UploadService uploadService,
        ILogger<FileProcessorService> logger,
        [FromKeyedServices("metrics")] FileLogger metricsLogger,
        [FromKeyedServices("compression")] FileLogger compressionLogger,
        [FromKeyedServices("upload")] FileLogger uploadLogger,
        [FromKeyedServices("compression_algorithm_performance")] FileLogger compressionAlgorithmLogger,
        StatusUpdateNotifier statusUpdateNotifier,
        IProductImageUpdateQueue updateQueue,
        SystemMetricsCollector metricsCollector)
    {
        _options = options;
        _compressionService = compressionService;
        _uploadService = uploadService;
        _logger = logger;

        _compressionSemaphore = new SemaphoreSlim(options.MaxConcurrentCompressions, options.MaxConcurrentCompressions);
        _uploadSemaphore = new SemaphoreSlim(options.MaxConcurrentUploads, options.MaxConcurrentUploads);
        _compressionLogger = compressionLogger;
        _uploadLogger = uploadLogger;
        _metricsLogger = metricsLogger;
        _compressionAlgorithmLogger = compressionAlgorithmLogger;
        _statusNotifier = statusUpdateNotifier;
        _updateQueue = updateQueue;
        _metricsCollector = metricsCollector;
    }

    public void InitializeFolders()
    {
        var basePath = _options.BasePath;
        Directory.CreateDirectory(Path.Combine(basePath, _options.IncomingFolder));
        Directory.CreateDirectory(Path.Combine(basePath, _options.ProcessingFolder));
        Directory.CreateDirectory(Path.Combine(basePath, _options.CompressedFolder));
        Directory.CreateDirectory(Path.Combine(basePath, _options.UploadableFolder));
        var compressionFailedFolder = string.IsNullOrWhiteSpace(_options.CompressionFailedFolder)
            ? _options.FailedFolder
            : _options.CompressionFailedFolder;
        var uploadFailedFolder = string.IsNullOrWhiteSpace(_options.UploadFailedFolder)
            ? _options.FailedFolder
            : _options.UploadFailedFolder;
        var uploadStagingFailedFolder = string.IsNullOrWhiteSpace(_options.UploadStagingFailedFolder)
            ? uploadFailedFolder
            : _options.UploadStagingFailedFolder;

        if (!string.IsNullOrWhiteSpace(compressionFailedFolder))
            Directory.CreateDirectory(Path.Combine(basePath, compressionFailedFolder));
        if (!string.IsNullOrWhiteSpace(uploadFailedFolder)
            && !string.Equals(uploadFailedFolder, compressionFailedFolder, StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.Combine(basePath, uploadFailedFolder));
        }
        if (!string.IsNullOrWhiteSpace(uploadStagingFailedFolder)
            && !string.Equals(uploadStagingFailedFolder, compressionFailedFolder, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uploadStagingFailedFolder, uploadFailedFolder, StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.Combine(basePath, uploadStagingFailedFolder));
        }

        _logger.LogInformation("Initialized folders at {BasePath}", basePath);
    }

    public IReadOnlyList<FileInfo> GetNextBatch(int batchSize, string folderPath)
    {
        var path = Path.Combine(_options.BasePath, folderPath);
        if (!Directory.Exists(path))
            return Array.Empty<FileInfo>();

        var imageExtensions = new[] { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif" };

        var files = new DirectoryInfo(path)
            .GetFiles()
            .Where(f =>
                imageExtensions.Contains(f.Extension.ToLowerInvariant()) &&
                IsFileReady(f.FullName))
            .OrderBy(f => f.CreationTimeUtc)
            .Take(batchSize)
            .ToList();

        return files;
    }

    private static bool IsFileReady(string filePath)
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
        catch (IOException)
        {
            return false;
        }
    }

    private static async Task<bool> TryMoveFileAsync(
        string source,
        string destination,
        CancellationToken ct,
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
                // Often transient (file briefly locked by another process) — retry a few times
                await Task.Delay(delayMs * (i + 1), ct);
            }
            catch (IOException)
            {
                // Final attempt failed, give up
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                // Final attempt failed, give up
                return false;
            }
        }

        return false;
    }

    public async Task CompressBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken)
    {
        const string compressedExtension = ".jpg";

        var processingPath = Path.Combine(_options.BasePath, _options.ProcessingFolder);
        var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
        var uploadablePath = Path.Combine(_options.BasePath, _options.UploadableFolder);
        var failedPath = Path.Combine(
            _options.BasePath,
            string.IsNullOrWhiteSpace(_options.CompressionFailedFolder)
                ? _options.FailedFolder
                : _options.CompressionFailedFolder);
        var uploadStagingFailedPath = Path.Combine(
            _options.BasePath,
            string.IsNullOrWhiteSpace(_options.UploadStagingFailedFolder)
                ? (string.IsNullOrWhiteSpace(_options.UploadFailedFolder)
                    ? _options.FailedFolder
                    : _options.UploadFailedFolder)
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
                var compressedFileName = Path.GetFileNameWithoutExtension(originalFileName) + compressedExtension;
                var processingFilePath = Path.Combine(processingPath, originalFileName);
                var compressedFilePath = Path.Combine(compressedPath, compressedFileName);
                var uploadableFilePath = Path.Combine(uploadablePath, compressedFileName);
                var failedFilePath = Path.Combine(failedPath, originalFileName);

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

                    if (!await TryMoveFileAsync(file.FullName, processingFilePath, ct))
                    {
                        _logger.LogWarning(
                            "Could not move {File} from incoming to processing after retries — moving to compression failed",
                            originalFileName);

                        if (File.Exists(file.FullName))
                        {
                            File.Move(file.FullName, failedFilePath, overwrite: true);
                        }

                        Interlocked.Increment(ref failed);
                        return;
                    }

                    _statusNotifier.RequestStatusUpdateIfNeeded();

                    bool success = await _compressionService.CompressToJpegAsync(
                        processingFilePath,
                        compressedFilePath,
                        _options.CompressionQuality,
                        _options.TransparencyBackground,
                        ct);

                    if (!success)
                    {
                        _logger.LogWarning("Compression failed for {File}, moved to failed", originalFileName);
                        File.Move(processingFilePath, failedFilePath, overwrite: true);
                        Interlocked.Increment(ref failed);
                        return;
                    }

                    File.Delete(processingFilePath);
                    Interlocked.Increment(ref succeeded);

                if (!await TryMoveFileAsync(compressedFilePath, uploadableFilePath, ct))
                {
                    var sourceExists = File.Exists(compressedFilePath);
                    var destExists = File.Exists(uploadableFilePath);

                    if (!sourceExists && destExists)
                    {
                        _logger.LogWarning(
                            "Move from compressed to uploadable reported failure for {File}, but source '{Source}' is missing and destination '{Destination}' exists. Treating as succeeded.",
                            originalFileName,
                            compressedFilePath,
                            uploadableFilePath);
                        return;
                    }

                    if (!sourceExists && !destExists)
                    {
                        _logger.LogError(
                            "Compressed file {File} is missing from '{Source}' and not found in uploadable '{Destination}' after move failure. Possible external delete.",
                            originalFileName,
                            compressedFilePath,
                            uploadableFilePath);
                        Interlocked.Increment(ref failed);
                        Interlocked.Decrement(ref succeeded);
                        return;
                    }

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

                    Interlocked.Increment(ref failed);
                    Interlocked.Decrement(ref succeeded);
                }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Error compressing {FileName}", originalFileName);
                    if (File.Exists(processingFilePath))
                        File.Move(processingFilePath, failedFilePath, overwrite: true);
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

    public async Task UploadBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken)
    {
        var failedPath = Path.Combine(
            _options.BasePath,
            string.IsNullOrWhiteSpace(_options.UploadFailedFolder)
                ? _options.FailedFolder
                : _options.UploadFailedFolder);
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

    public async Task ProcessBatchForTestingWithoutUploadAsync(
        IReadOnlyList<FileInfo> batch,
        CancellationToken cancellationToken)
    {
        const string compressedExtension = ".jpg";

        var processingPath = Path.Combine(_options.BasePath, _options.ProcessingFolder);
        var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
        var uploadablePath = Path.Combine(_options.BasePath, _options.UploadableFolder);
        var failedPath = Path.Combine(
            _options.BasePath,
            string.IsNullOrWhiteSpace(_options.CompressionFailedFolder)
                ? _options.FailedFolder
                : _options.CompressionFailedFolder);

        var batchSw = Stopwatch.StartNew();

        int succeeded = 0;
        int failed = 0;
        int skipped = 0;
        long totalOriginalBytes = 0;
        long totalCompressedBytes = 0;

        _compressionLogger.LogSectionStart($"Batch {batch.Count} files (Parallel)");

        var parallelism = Math.Min(batch.Count, _options.MaxConcurrentCompressions);
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = parallelism,
            CancellationToken = cancellationToken
        };

        await Parallel.ForEachAsync(batch, parallelOptions, async (file, ct) =>
        {
            var originalFileName = file.Name;
            var compressedFileName = Path.GetFileNameWithoutExtension(originalFileName) + compressedExtension;
            var processingFilePath = Path.Combine(processingPath, originalFileName);
            var compressedFilePath = Path.Combine(compressedPath, compressedFileName);
            var uploadableFilePath = Path.Combine(uploadablePath, compressedFileName);
            var failedFilePath = Path.Combine(failedPath, originalFileName);

            try
            {
                if (!file.Exists)
                {
                    Interlocked.Increment(ref skipped);
                    return;
                }

                if (!IsFileReady(file.FullName))
                {
                    _logger.LogDebug("Skipping {File} � still being written", originalFileName);
                    Interlocked.Increment(ref skipped);
                    return;
                }

                long originalBytes = file.Length;

                File.Move(file.FullName, processingFilePath, overwrite: true);

                var itemSw = Stopwatch.StartNew();

                bool success = await _compressionService.CompressToJpegAsync(
                    processingFilePath,
                    compressedFilePath,
                    _options.CompressionQuality,
                    _options.TransparencyBackground,
                    ct);

                itemSw.Stop();

                if (!success)
                {
                    _logger.LogWarning("Compression returned failure for {File}", originalFileName);
                    File.Move(processingFilePath, failedFilePath, overwrite: true);
                    Interlocked.Increment(ref failed);
                    return;
                }

                long compressedBytes = new FileInfo(compressedFilePath).Length;

                Interlocked.Add(ref totalOriginalBytes, originalBytes);
                Interlocked.Add(ref totalCompressedBytes, compressedBytes);
                Interlocked.Increment(ref succeeded);

                _compressionLogger.LogCompressionResult(
                    originalFileName,
                    originalBytes,
                    compressedBytes,
                    itemSw.ElapsedMilliseconds);

                File.Delete(processingFilePath);

                if (!await TryMoveFileAsync(compressedFilePath, uploadableFilePath, ct))
                {
                    var sourceExists = File.Exists(compressedFilePath);
                    var destExists = File.Exists(uploadableFilePath);

                    if (!sourceExists && destExists)
                    {
                        _logger.LogWarning(
                            "Move from compressed to uploadable reported failure for {File}, but source '{Source}' is missing and destination '{Destination}' exists. Treating as succeeded.",
                            originalFileName,
                            compressedFilePath,
                            uploadableFilePath);
                        return;
                    }

                    if (!sourceExists && !destExists)
                    {
                        _logger.LogError(
                            "Compressed file {File} is missing from '{Source}' and not found in uploadable '{Destination}' after move failure. Possible external delete.",
                            originalFileName,
                            compressedFilePath,
                            uploadableFilePath);
                        Interlocked.Increment(ref failed);
                        Interlocked.Decrement(ref succeeded);
                        return;
                    }

                    var compressedFailedPath = Path.Combine(failedPath, compressedFileName);
                    try
                    {
                        File.Move(compressedFilePath, compressedFailedPath, overwrite: true);
                        _logger.LogWarning(
                            "Could not move compressed file {File} from '{Source}' to uploadable '{Destination}' after retries — moved compressed file to compression failed '{FailedPath}'",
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

                    Interlocked.Increment(ref failed);
                    Interlocked.Decrement(ref succeeded);
                    return;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Error compressing {FileName}", originalFileName);
                if (File.Exists(processingFilePath))
                    File.Move(processingFilePath, failedFilePath, overwrite: true);
                Interlocked.Increment(ref failed);
            }
        });

        batchSw.Stop();

        _compressionLogger.LogCompressionBatchSummary(
            succeeded,
            totalOriginalBytes,
            totalCompressedBytes,
            batchSw.ElapsedMilliseconds,
            failed,
            skipped);

        _compressionLogger.LogSectionEnd($"Batch {batch.Count} files");

        _logger.LogInformation(
            "[Compression] Parallel Batch done � {Ok} ok / {Fail} fail / {Skip} skip in {Ms} ms",
            succeeded, failed, skipped, batchSw.ElapsedMilliseconds);
    }

    public async Task ProcessBatchForTestingWithoutUploadNoParalellismAsync(
    IReadOnlyList<FileInfo> batch,
    CancellationToken cancellationToken)
    {
        const string compressedExtension = ".jpg";

        var processingPath = Path.Combine(_options.BasePath, _options.ProcessingFolder);
        var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
        var uploadablePath = Path.Combine(_options.BasePath, _options.UploadableFolder);
        var failedPath = Path.Combine(
            _options.BasePath,
            string.IsNullOrWhiteSpace(_options.CompressionFailedFolder)
                ? _options.FailedFolder
                : _options.CompressionFailedFolder);

        var batchSw = Stopwatch.StartNew();

        int succeeded = 0;
        int failed = 0;
        int skipped = 0;
        long totalOriginalBytes = 0;
        long totalCompressedBytes = 0;

        _compressionLogger.LogSectionStart($"Batch {batch.Count} files (Sequential)");

        foreach (var file in batch)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var originalFileName = file.Name;
            var compressedFileName = Path.GetFileNameWithoutExtension(originalFileName) + compressedExtension;
            var processingFilePath = Path.Combine(processingPath, originalFileName);
            var compressedFilePath = Path.Combine(compressedPath, compressedFileName);
            var uploadableFilePath = Path.Combine(uploadablePath, compressedFileName);
            var failedFilePath = Path.Combine(failedPath, originalFileName);

            try
            {
                if (!file.Exists)
                {
                    skipped++;
                    continue;
                }

                if (!IsFileReady(file.FullName))
                {
                    _logger.LogDebug("Skipping {File} � still being written", originalFileName);
                    skipped++;
                    continue;
                }

                long originalBytes = file.Length;

                File.Move(file.FullName, processingFilePath, overwrite: true);

                var itemSw = Stopwatch.StartNew();

                bool success = await _compressionService.CompressToJpegAsync(
                    processingFilePath,
                    compressedFilePath,
                    _options.CompressionQuality,
                    _options.TransparencyBackground,
                    cancellationToken);

                itemSw.Stop();

                if (!success)
                {
                    _logger.LogWarning("Compression returned failure for {File}", originalFileName);
                    File.Move(processingFilePath, failedFilePath, overwrite: true);
                    failed++;
                    continue;
                }

                long compressedBytes = new FileInfo(compressedFilePath).Length;

                totalOriginalBytes += originalBytes;
                totalCompressedBytes += compressedBytes;
                succeeded++;

                _compressionLogger.LogCompressionResult(
                    originalFileName,
                    originalBytes,
                    compressedBytes,
                    itemSw.ElapsedMilliseconds);

                File.Delete(processingFilePath);

                if (!await TryMoveFileAsync(compressedFilePath, uploadableFilePath, cancellationToken))
                {
                    var sourceExists = File.Exists(compressedFilePath);
                    var destExists = File.Exists(uploadableFilePath);

                    if (!sourceExists && destExists)
                    {
                        _logger.LogWarning(
                            "Move from compressed to uploadable reported failure for {File}, but source '{Source}' is missing and destination '{Destination}' exists. Treating as succeeded.",
                            originalFileName,
                            compressedFilePath,
                            uploadableFilePath);
                        continue;
                    }

                    if (!sourceExists && !destExists)
                    {
                        _logger.LogError(
                            "Compressed file {File} is missing from '{Source}' and not found in uploadable '{Destination}' after move failure. Possible external delete.",
                            originalFileName,
                            compressedFilePath,
                            uploadableFilePath);
                        failed++;
                        succeeded--;
                        continue;
                    }

                    var compressedFailedPath = Path.Combine(failedPath, compressedFileName);
                    try
                    {
                        File.Move(compressedFilePath, compressedFailedPath, overwrite: true);
                        _logger.LogWarning(
                            "Could not move compressed file {File} from '{Source}' to uploadable '{Destination}' after retries — moved compressed file to compression failed '{FailedPath}'",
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

                    failed++;
                    succeeded--;
                    continue;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Error compressing {FileName}", originalFileName);
                if (File.Exists(processingFilePath))
                    File.Move(processingFilePath, failedFilePath, overwrite: true);
                failed++;
            }
        }

        batchSw.Stop();

        _compressionLogger.LogCompressionBatchSummary(
            succeeded,
            totalOriginalBytes,
            totalCompressedBytes,
            batchSw.ElapsedMilliseconds,
            failed,
            skipped);

        _compressionLogger.LogSectionEnd($"Batch {batch.Count} files");

        _logger.LogInformation(
            "[Compression] Sequential Batch done � {Ok} ok / {Fail} fail / {Skip} skip in {Ms} ms",
            succeeded, failed, skipped, batchSw.ElapsedMilliseconds);
    }

    public async Task ProcessBatchForTestingAlgorithmWithoutUploadAsync(
        IReadOnlyList<FileInfo> batch,
        CancellationToken cancellationToken)
    {
        const string compressedExtension = ".jpg";

        var processingPath = Path.Combine(_options.BasePath, _options.ProcessingFolder);
        var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
        var uploadablePath = Path.Combine(_options.BasePath, _options.UploadableFolder);
        var failedPath = Path.Combine(
            _options.BasePath,
            string.IsNullOrWhiteSpace(_options.CompressionFailedFolder)
                ? _options.FailedFolder
                : _options.CompressionFailedFolder);

        int skipped = 0;

        _compressionLogger.LogSectionStart($"Batch {batch.Count} files");

        foreach (var file in batch)
        {
            var originalFileName = file.Name;
            var compressedFileName = Path.GetFileNameWithoutExtension(originalFileName) + compressedExtension;
            var processingFilePath = Path.Combine(processingPath, originalFileName);
            var compressedFilePath = Path.Combine(compressedPath, compressedFileName);
            var uploadableFilePath = Path.Combine(uploadablePath, compressedFileName);
            var failedFilePath = Path.Combine(failedPath, originalFileName);

            try
            {
                if (!file.Exists)
                {
                    skipped++;
                    continue;
                }

                if (!IsFileReady(file.FullName))
                {
                    _logger.LogDebug("Skipping {File} � still being written", originalFileName);
                    skipped++;
                    continue;
                }

                long originalBytes = file.Length;
                File.Move(file.FullName, processingFilePath, overwrite: true);

                var benchmark = new CompressionAlgorithmBenchmark(_compressionAlgorithmLogger, quality: 70);
                await benchmark.RunAsync(processingFilePath);

                File.Delete(processingFilePath);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error compressing {FileName}", originalFileName);
            }
        }
    }

    public async Task UploadBatchForTestingAsync(
        IReadOnlyList<FileInfo> batch,
        CancellationToken cancellationToken)
    {
        var failedPath = Path.Combine(
            _options.BasePath,
            string.IsNullOrWhiteSpace(_options.CompressionFailedFolder)
                ? _options.FailedFolder
                : _options.CompressionFailedFolder);
        var parallelism = Math.Min(batch.Count, _options.MaxConcurrentUploads);

        var batchSw = Stopwatch.StartNew();
        int succeeded = 0;
        int failed = 0;
        int totalRetries = 0;
        long totalBytes = 0;

        _uploadLogger.LogSectionStart($"Batch {batch.Count} files  parallelism={parallelism}");

        await Parallel.ForEachAsync(
            batch,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = parallelism,
                CancellationToken = cancellationToken
            },
            async (file, ct) =>
            {
                if (!file.Exists) return;

                var fileName = file.Name;
                var filePath = file.FullName;
                var fileBytes = file.Length;
                var uploadResult = new UploadResult { Success = false };
                int retryCount = 0;

                var itemSw = Stopwatch.StartNew();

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

                    itemSw.Stop();

                    if (uploadResult.Success)
                    {
                        Interlocked.Increment(ref succeeded);
                        Interlocked.Add(ref totalBytes, fileBytes);
                        Interlocked.Add(ref totalRetries, retryCount);

                        _uploadLogger.LogUploadResult(fileName, fileBytes, itemSw.ElapsedMilliseconds, retryCount);

                        await _updateQueue.EnqueueAsync(uploadResult.S3Key!, ct);

                        File.Delete(filePath);
                    }
                    else if (uploadResult.FailureReason == UploadFailureReason.NetworkUnavailable)
                    {
                        itemSw.Stop();
                        _logger.LogWarning(
                            "Network unavailable for {File} after {Max} retries — keeping in uploadable for retry (test mode)",
                            fileName,
                            _options.MaxRetryAttempts);
                    }
                    else
                    {
                        itemSw.Stop();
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
                    itemSw.Stop();
                    Interlocked.Increment(ref failed);
                    _logger.LogError(ex, "Unexpected error during upload of {File}", fileName);
                }
            });

        batchSw.Stop();

        _uploadLogger.LogUploadBatchSummary(
            succeeded,
            totalBytes,
            batchSw.ElapsedMilliseconds,
            failed,
            totalRetries);

        _uploadLogger.LogSectionEnd($"Batch {batch.Count} files");

        _logger.LogInformation(
            "[Upload] Batch done � {Ok} ok / {Fail} fail in {Ms} ms  ({MB:F2} MB @ {Speed:F2} MB/s)",
            succeeded,
            failed,
            batchSw.ElapsedMilliseconds,
            totalBytes / 1_048_576.0,
            batchSw.ElapsedMilliseconds > 0 ? totalBytes / 1_048_576.0 / (batchSw.ElapsedMilliseconds / 1000.0) : 0);
    }


    /*      
    ffmpeg is used for JPEG-XL compression.
    ffmpeg's libjxl wrapper documentation reference:
            9.12 libjxl
            libjxl JPEG XL encoder wrapper.

            Requires the presence of the libjxl headers and library during configuration. You need to explicitly configure the build with --enable-libjxl.

            9.12.1 Options
            The libjxl wrapper supports the following options:

            distance
            Set the target Butteraugli distance. This is a quality setting: lower distance yields higher quality, with distance=1.0 roughly comparable to libjpeg Quality 90 for photographic content. Setting distance=0.0 yields true lossless encoding. Valid values range between 0.0 and 15.0, and sane values rarely exceed 5.0. Setting distance=0.1 usually attains transparency for most input. The default is 1.0.

            effort
            Set the encoding effort used. Higher effort values produce more consistent quality and usually produces a better quality/bpp curve, at the cost of more CPU time required. Valid values range from 1 to 9, and the default is 7.

            modular
            Force the encoder to use Modular mode instead of choosing automatically. The default is to use VarDCT for lossy encoding and Modular for lossless. VarDCT is generally superior to Modular for lossy encoding but does not support lossless encoding.
    */

    public async Task ProcessBatchWithAllFormatsTestAsync(
    IReadOnlyList<FileInfo> batch,
    CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var results = new ConcurrentBag<CompressionResult>();

        _compressionLogger.LogSectionStart($"Compression Comparison ({batch.Count} files)");

        await Parallel.ForEachAsync(
            batch,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, _options.MaxConcurrentCompressions / 3),
                CancellationToken = cancellationToken
            },
            async (fileInfo, ct) =>
            {
                var processingPath = Path.Combine(_options.BasePath, _options.ProcessingFolder);
                var compressedPath = Path.Combine(_options.BasePath, "compressed");
                var failedPath = Path.Combine(_options.BasePath, _options.FailedFolder);

                var originalFileName = fileInfo.Name;
                var baseFileName = Path.GetFileNameWithoutExtension(originalFileName);
                var processingFilePath = Path.Combine(processingPath, originalFileName);

                var formatResults = new List<CompressionResult>();

                try
                {
                    if (!fileInfo.Exists)
                        return;

                    if (!await TryMoveFileAsync(fileInfo.FullName, processingFilePath, ct))
                    {
                        _logger.LogWarning(
                            "Could not move {File} from incoming to processing after retries — skipping in comparison run",
                            originalFileName);
                        return;
                    }

                    var tasks = new List<Task<CompressionResult?>>();
                    _statusNotifier.RequestStatusUpdateIfNeeded();
                    var jpegDest = Path.Combine(compressedPath, $"{baseFileName}_jpeg.jpg");
                    tasks.Add(
                        RunCompressionAsync(
                            "JPEG",
                            processingFilePath,
                            jpegDest,
                            fileInfo,
                            ct,
                            () => _compressionService.CompressToJpegAsync(
                                processingFilePath,
                                jpegDest,
                                _options.CompressionQuality,
                                _options.TransparencyBackground,
                                ct)
                        )
                    );

                    foreach (var test in JxlLossyTestMatrix)
                    {
                        var dest = Path.Combine(compressedPath, $"{baseFileName}_{test.Name.Replace(" ", "_")}.jxl");
                        tasks.Add(
                            RunCompressionAsync(
                                test.Name,
                                processingFilePath,
                                dest,
                                fileInfo,
                                ct,
                                () => _compressionService.CompressToJpegXLLossyAsync(
                                    processingFilePath,
                                    dest,
                                    test.distance,
                                    test.effort,
                                    test.modular,
                                    ct),
                                distance: test.distance,
                                effort: test.effort,
                                modular: test.modular
                            )
                        );
                    }

                    foreach (var test in JxlLosslessTestMatrix)
                    {
                        var dest = Path.Combine(compressedPath, $"{baseFileName}_{test.Name.Replace(" ", "_")}.jxl");
                        tasks.Add(
                            RunCompressionAsync(
                                test.Name,
                                processingFilePath,
                                dest,
                                fileInfo,
                                ct,
                                () => _compressionService.CompressToJpegXLLosslessAsync(
                                    processingFilePath,
                                    dest,
                                    test.effort,
                                    ct),
                                distance: 0.0,
                                effort: test.effort,
                                modular: true
                            )
                        );
                    }

                    var completed = await Task.WhenAll(tasks);

                    foreach (var result in completed.Where(r => r != null))
                    {
                        formatResults.Add(result!);
                        results.Add(result!);

                        //_compressionLogger.LogCompressionResult(
                        //    result!.OriginalFileName,
                        //    result.Format,
                        //    result.Distance,
                        //    result.Effort,
                        //    result.Modular,
                        //    result.OriginalSize,
                        //    result.CompressedSize,
                        //    result.CompressionTimeMs
                        //);
                    }

                    File.Delete(processingFilePath);

                    if (formatResults.Count > 0)
                    {
                        var best = formatResults.OrderBy(r => r.CompressedSize).First();
                        var summary = formatResults.Select(r =>
                            $"{r.Format} (d={r.Distance} e={r.Effort} m={r.Modular}): {r.CompressedSize / 1024.0:F1}KB ({(double)r.CompressedSize / r.OriginalSize * 100:F1}%)");

                        _logger.LogInformation(
                            "Compared {File} ({Size:F1}KB) � Best: {Best} � All: {All}",
                            originalFileName,
                            fileInfo.Length / 1024.0,
                            best.Format,
                            string.Join(", ", summary));
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Compression test failed for {File}", originalFileName);

                    try
                    {
                        if (File.Exists(processingFilePath))
                            File.Move(processingFilePath,
                                Path.Combine(failedPath, originalFileName),
                                overwrite: true);
                    }
                    catch { }
                }
                finally
                {
                    _statusNotifier.RequestStatusUpdateIfNeeded();
                }
            });

        sw.Stop();

        if (!results.Any())
        {
            _compressionLogger.LogSectionEnd($"Compression Comparison ({batch.Count} files)");
            return;
        }

        foreach (var group in results.GroupBy(r => r.Format)
                                     .OrderBy(g => g.Average(r => r.CompressionTimeMs)))
        {
            var count = group.Count();
            var avgRatio = group.Average(r => (double)r.CompressedSize / r.OriginalSize * 100);
            var avgTime = group.Average(r => r.CompressionTimeMs);
            var savedMB = group.Sum(r => r.OriginalSize - r.CompressedSize) / 1024.0 / 1024.0;

            //_compressionLogger.LogCompressionSummary(
            //    group.Key,
            //    count,
            //    avgRatio,
            //    avgTime,
            //    savedMB
            //);
        }

        _compressionLogger.Log($"Total test time: {sw.ElapsedMilliseconds} ms");
        _compressionLogger.LogSectionEnd($"Compression Comparison ({batch.Count} files)");
    }


    private async Task<CompressionResult?> RunCompressionAsync(
        string formatName,
        string sourcePath,
        string destinationPath,
        FileInfo originalFile,
        CancellationToken ct,
        Func<Task<bool>> compress,
        double? distance = null,
        int? effort = null,
        bool? modular = null)
    {
        await _compressionSemaphore.WaitAsync(ct);
        var sw = Stopwatch.StartNew();

        try
        {
            if (!await compress())
                return null;

            sw.Stop();

            return new CompressionResult
            {
                OriginalFileName = originalFile.Name,
                Format = formatName,
                Distance = distance,
                Effort = effort,
                Modular = modular,
                OriginalSize = originalFile.Length,
                CompressedSize = new FileInfo(destinationPath).Length,
                CompressionTimeMs = sw.ElapsedMilliseconds,
                FilePath = destinationPath,
                Success = true
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{Format} failed for {File}", formatName, originalFile.Name);
            return null;
        }
        finally
        {
            _statusNotifier.RequestStatusUpdateIfNeeded();
            _compressionSemaphore.Release();
        }
    }



    private static readonly JxlTestCase[] JxlLossyTestMatrix =
    {
        new("JXL d0.1 e5", distance: 0.1, effort: 5, modular: false),
        new("JXL d0.5 e5", distance: 0.5, effort: 5, modular: false),
        new("JXL d0.5 e7", distance: 0.5, effort: 7, modular: false),
        new("JXL d1.0 e5", distance: 1.0, effort: 5, modular: false),
        new("JXL d1.0 e7", distance: 1.0, effort: 7, modular: false),
        new("JXL d1.5 e7", distance: 1.5, effort: 7, modular: false),
        new("JXL d2.0 e7", distance: 2.0, effort: 7, modular: false)
    };

    private static readonly JxlTestCase[] JxlLosslessTestMatrix =
    {
        new("JXL lossless e5", distance: 0.0, effort: 5, modular: true),
        new("JXL lossless e7", distance: 0.0, effort: 7, modular: true),
        new("JXL lossless e9", distance: 0.0, effort: 9, modular: true)
    };

    private record JxlTestCase(
        string Name,
        double distance,
        int effort,
        bool modular);


    private class CompressionResult
    {
        public string OriginalFileName { get; set; } = string.Empty;
        public string Format { get; set; } = string.Empty;

        public double? Distance { get; set; } 
        public int? Effort { get; set; }
        public bool? Modular { get; set; } 

        public long OriginalSize { get; set; }
        public long CompressedSize { get; set; }
        public long CompressionTimeMs { get; set; }
        public string FilePath { get; set; } = string.Empty;
        public bool Success { get; set; }
    }

}