using ImageDealer.DevTools.Logging;
using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

#pragma warning disable CA1416

namespace ImageDealer.DevTools;

/// <summary>
/// Runs compression and upload batches with performance logging for testing.
/// Uses the same folder structure as FileProcessorService but adds detailed logging.
/// </summary>
public sealed class FileProcessorBatchRunner
{
    private readonly ImageDealerConfiguration _options;
    private readonly IImageCompressionService _compressionService;
    private readonly IS3UploadService _uploadService;
    private readonly ILogger<FileProcessorBatchRunner> _logger;
    private readonly FileLogger _compressionLogger;
    private readonly FileLogger _uploadLogger;
    private readonly FileLogger _compressionAlgorithmLogger;
    private readonly IProductImageUpdateQueue _updateQueue;

    public FileProcessorBatchRunner(
        ImageDealerConfiguration options,
        IImageCompressionService compressionService,
        IS3UploadService uploadService,
        ILogger<FileProcessorBatchRunner> logger,
        FileLogger compressionLogger,
        FileLogger uploadLogger,
        FileLogger compressionAlgorithmLogger,
        IProductImageUpdateQueue updateQueue)
    {
        _options = options;
        _compressionService = compressionService;
        _uploadService = uploadService;
        _logger = logger;
        _compressionLogger = compressionLogger;
        _uploadLogger = uploadLogger;
        _compressionAlgorithmLogger = compressionAlgorithmLogger;
        _updateQueue = updateQueue;
    }

    private static bool IsFileReady(string filePath)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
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
                await Task.Delay(delayMs * (i + 1), ct);
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    /// <summary>Compresses a batch (parallel) with performance logging; moves to uploadable or failed.</summary>
    public async Task ProcessBatchForTestingWithoutUploadAsync(
        IReadOnlyList<FileInfo> batch,
        CancellationToken cancellationToken)
    {
        const string compressedExtension = ".jpg";

        var compressingPath = Path.Combine(_options.BasePath, _options.CompressingFolder);
        var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
        var uploadablePath = Path.Combine(_options.BasePath, _options.UploadableFolder);
        var failedPath = Path.Combine(_options.BasePath, _options.CompressionFailedFolder);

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
            var compressingFilePath = Path.Combine(compressingPath, originalFileName);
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
                    _logger.LogDebug("Skipping {File} — still being written", originalFileName);
                    Interlocked.Increment(ref skipped);
                    return;
                }

                long originalBytes = file.Length;

                File.Move(file.FullName, compressingFilePath, overwrite: true);

                var itemSw = Stopwatch.StartNew();

                bool success = await _compressionService.CompressToJpegAsync(
                    compressingFilePath,
                    compressedFilePath,
                    _options.CompressionQuality,
                    _options.TransparencyBackground,
                    ct);

                itemSw.Stop();

                if (!success)
                {
                    _logger.LogWarning("Compression returned failure for {File}", originalFileName);
                    File.Move(compressingFilePath, failedFilePath, overwrite: true);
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

                File.Delete(compressingFilePath);

                if (!await TryMoveFileAsync(compressedFilePath, uploadableFilePath, ct))
                {
                    var sourceExists = File.Exists(compressedFilePath);
                    var destExists = File.Exists(uploadableFilePath);

                    if (!sourceExists && destExists)
                    {
                        _logger.LogWarning(
                            "Move from compressed to uploadable reported failure for {File}, but source missing and destination exists. Treating as succeeded.",
                            originalFileName);
                        return;
                    }

                    if (!sourceExists && !destExists)
                    {
                        _logger.LogError(
                            "Compressed file {File} is missing after move failure. Possible external delete.",
                            originalFileName);
                        Interlocked.Increment(ref failed);
                        Interlocked.Decrement(ref succeeded);
                        return;
                    }

                    var compressedFailedPath = Path.Combine(failedPath, compressedFileName);
                    try
                    {
                        File.Move(compressedFilePath, compressedFailedPath, overwrite: true);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to move compressed file {File} to failed folder", originalFileName);
                    }
                    Interlocked.Increment(ref failed);
                    Interlocked.Decrement(ref succeeded);
                    return;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Error compressing {FileName}", originalFileName);
                if (File.Exists(compressingFilePath))
                    File.Move(compressingFilePath, failedFilePath, overwrite: true);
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
            "[Compression] Parallel Batch done — {Ok} ok / {Fail} fail / {Skip} skip in {Ms} ms",
            succeeded, failed, skipped, batchSw.ElapsedMilliseconds);
    }

    /// <summary>Compresses a batch (sequential) with performance logging.</summary>
    public async Task ProcessBatchForTestingWithoutUploadNoParalellismAsync(
        IReadOnlyList<FileInfo> batch,
        CancellationToken cancellationToken)
    {
        const string compressedExtension = ".jpg";

        var compressingPath = Path.Combine(_options.BasePath, _options.CompressingFolder);
        var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
        var uploadablePath = Path.Combine(_options.BasePath, _options.UploadableFolder);
        var failedPath = Path.Combine(_options.BasePath, _options.CompressionFailedFolder);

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
            var compressingFilePath = Path.Combine(compressingPath, originalFileName);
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
                    _logger.LogDebug("Skipping {File} — still being written", originalFileName);
                    skipped++;
                    continue;
                }

                long originalBytes = file.Length;

                File.Move(file.FullName, compressingFilePath, overwrite: true);

                var itemSw = Stopwatch.StartNew();

                bool success = await _compressionService.CompressToJpegAsync(
                    compressingFilePath,
                    compressedFilePath,
                    _options.CompressionQuality,
                    _options.TransparencyBackground,
                    cancellationToken);

                itemSw.Stop();

                if (!success)
                {
                    _logger.LogWarning("Compression returned failure for {File}", originalFileName);
                    File.Move(compressingFilePath, failedFilePath, overwrite: true);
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

                File.Delete(compressingFilePath);

                if (!await TryMoveFileAsync(compressedFilePath, uploadableFilePath, cancellationToken))
                {
                    var sourceExists = File.Exists(compressedFilePath);
                    var destExists = File.Exists(uploadableFilePath);

                    if (!sourceExists && destExists)
                    {
                        _logger.LogWarning(
                            "Move from compressed to uploadable reported failure for {File}, but source missing and destination exists.",
                            originalFileName);
                        continue;
                    }

                    if (!sourceExists && !destExists)
                    {
                        _logger.LogError("Compressed file {File} is missing after move failure.", originalFileName);
                        failed++;
                        succeeded--;
                        continue;
                    }

                    var compressedFailedPath = Path.Combine(failedPath, compressedFileName);
                    try
                    {
                        File.Move(compressedFilePath, compressedFailedPath, overwrite: true);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to move compressed file {File} to failed folder", originalFileName);
                    }
                    failed++;
                    succeeded--;
                    continue;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Error compressing {FileName}", originalFileName);
                if (File.Exists(compressingFilePath))
                    File.Move(compressingFilePath, failedFilePath, overwrite: true);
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
            "[Compression] Sequential Batch done — {Ok} ok / {Fail} fail / {Skip} skip in {Ms} ms",
            succeeded, failed, skipped, batchSw.ElapsedMilliseconds);

        await Task.CompletedTask;
    }

    /// <summary>Runs CompressionAlgorithmBenchmark on each file in the batch (no upload).</summary>
    public async Task ProcessBatchForTestingAlgorithmWithoutUploadAsync(
        IReadOnlyList<FileInfo> batch,
        CancellationToken cancellationToken)
    {
        var compressingPath = Path.Combine(_options.BasePath, _options.CompressingFolder);
        var failedPath = Path.Combine(_options.BasePath, _options.CompressionFailedFolder);

        int skipped = 0;

        _compressionLogger.LogSectionStart($"Batch {batch.Count} files (Algorithm Benchmark)");

        foreach (var file in batch)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var originalFileName = file.Name;
            var compressingFilePath = Path.Combine(compressingPath, originalFileName);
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
                    _logger.LogDebug("Skipping {File} — still being written", originalFileName);
                    skipped++;
                    continue;
                }

                File.Move(file.FullName, compressingFilePath, overwrite: true);

                var benchmark = new CompressionAlgorithmBenchmark(_compressionAlgorithmLogger, quality: _options.CompressionQuality, _options.TransparencyBackground);
                await benchmark.RunAsync(compressingFilePath, cancellationToken);

                File.Delete(compressingFilePath);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error benchmarking {FileName}", originalFileName);
                if (File.Exists(compressingFilePath))
                    File.Move(compressingFilePath, failedFilePath, overwrite: true);
            }
        }

        _compressionLogger.LogSectionEnd($"Batch {batch.Count} files");
    }

    /// <summary>Uploads a batch with performance logging.</summary>
    public async Task UploadBatchForTestingAsync(
        IReadOnlyList<FileInfo> batch,
        CancellationToken cancellationToken)
    {
        var failedPath = Path.Combine(_options.BasePath, _options.UploadFailedFolder);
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
                        _logger.LogWarning(
                            "Network unavailable for {File} after {Max} retries — keeping in uploadable for retry (test mode)",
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
            "[Upload] Batch done — {Ok} ok / {Fail} fail in {Ms} ms  ({MB:F2} MB @ {Speed:F2} MB/s)",
            succeeded,
            failed,
            batchSw.ElapsedMilliseconds,
            totalBytes / 1_048_576.0,
            batchSw.ElapsedMilliseconds > 0 ? totalBytes / 1_048_576.0 / (batchSw.ElapsedMilliseconds / 1000.0) : 0);
    }
}
