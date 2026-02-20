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
    Task ProcessBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);
    Task ProcessBatchWithAllFormatsTestAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);
    Task ProcessBatchForTestingWithoutUploadAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);
    Task UploadBatchForTestingAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);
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
    private readonly StatusUpdateNotifier _statusNotifier;
    private readonly IProductImageUpdateService _updateHasuraService;
    private readonly SystemMetricsCollector _metricsCollector;

    public FileProcessorService(
        ImageDealerConfiguration options,
        IImageCompressionService compressionService,
        IS3UploadService uploadService,
        ILogger<FileProcessorService> logger,
        [FromKeyedServices("metrics")] FileLogger metricsLogger,
        [FromKeyedServices("compression")] FileLogger compressionLogger,
        [FromKeyedServices("upload")] FileLogger uploadLogger,
        StatusUpdateNotifier statusUpdateNotifier,
        IProductImageUpdateService updateHasuraService,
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
        _statusNotifier = statusUpdateNotifier;
        _updateHasuraService = updateHasuraService;
        _metricsCollector = metricsCollector;
    }

    public void InitializeFolders()
    {
        var basePath = _options.BasePath;
        Directory.CreateDirectory(Path.Combine(basePath, _options.IncomingFolder));
        Directory.CreateDirectory(Path.Combine(basePath, _options.ProcessingFolder));
        Directory.CreateDirectory(Path.Combine(basePath, _options.CompressedFolder));
        Directory.CreateDirectory(Path.Combine(basePath, _options.UploadableFolder));
        Directory.CreateDirectory(Path.Combine(basePath, _options.FailedFolder));

        _logger.LogInformation("Initialized folders at {BasePath}", basePath);
    }

    public IReadOnlyList<FileInfo> GetNextBatch(int batchSize, string filePath)
    {
        var path = Path.Combine(_options.BasePath, filePath);
        if (!Directory.Exists(path))
            return Array.Empty<FileInfo>();

        var imageExtensions = new[] { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif" };

        var files = new DirectoryInfo(path)
            .GetFiles()
            .Where(f =>
                imageExtensions.Contains(f.Extension.ToLowerInvariant()) &&
                IsFileReady(f))
            .OrderBy(f => f.CreationTimeUtc)
            .Take(batchSize)
            .ToList();

        return files;
    }

    private bool IsFileReady(FileInfo file)
    {
        var minAge = TimeSpan.FromSeconds(_options.FileStableSeconds);
        return (DateTime.UtcNow - file.LastWriteTimeUtc) > minAge;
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
                File.Move(source, destination, overwrite: false);
                return true;
            }
            catch (IOException) when (i < maxAttempts - 1)
            {
                await Task.Delay(delayMs * (i + 1), ct);
            }
        }
        return false;
    }

    public async Task ProcessBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken)
    {
        
        var sw = Stopwatch.StartNew();
        var compressedFiles = new ConcurrentBag<(string FileName, string CompressedPath)>();

        var maxParallelism = Math.Min(batch.Count, _options.MaxConcurrentCompressions);

        var compressedExtension = ".jpg";
        _logger.LogDebug($"Starting compression of {batch.Count} files to {compressedExtension} with parallelism {maxParallelism}.");
        await Parallel.ForEachAsync(
            batch,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallelism, CancellationToken = cancellationToken },
            async (fileInfo, ct) =>
            {
                var processingPath = Path.Combine(_options.BasePath, _options.ProcessingFolder);
                var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
                var failedPath = Path.Combine(_options.BasePath, _options.FailedFolder);

                var originalFileName = fileInfo.Name;

                var compressedFileName = Path.GetFileNameWithoutExtension(originalFileName) + compressedExtension;
                var processingFilePath = Path.Combine(processingPath, originalFileName);
                var compressedFilePath = Path.Combine(compressedPath, compressedFileName);
                var failedFilePath = Path.Combine(failedPath, originalFileName);

                try
                {
                    if (!fileInfo.Exists) return;

                    if (!await TryMoveFileAsync(fileInfo.FullName, processingFilePath, ct))
                    {
                        _logger.LogWarning("Could not move {File} to processing after retries, skipping", originalFileName);
                        return;
                    }

                    _logger.LogDebug("Moved {FileName} to processing", originalFileName);
                    _statusNotifier.RequestStatusUpdateIfNeeded();
                    await _compressionSemaphore.WaitAsync(ct);
                    try
                    {
                        bool success = await _compressionService.CompressToJpegAsync(
                            processingFilePath,
                            compressedFilePath,
                            _options.CompressionQuality,
                            _options.TransparencyBackground,
                            ct);

                        if (!success)
                        {
                            File.Move(processingFilePath, failedFilePath, overwrite: true);
                            _logger.LogWarning("Compression failed for {FileName}, moved to failed", originalFileName);
                            return;
                        }

                        File.Delete(processingFilePath);
                        compressedFiles.Add((compressedFileName, compressedFilePath));
                    }
                    finally
                    {
                        _compressionSemaphore.Release();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error compressing {FileName}", originalFileName);
                    try
                    {
                        if (File.Exists(processingFilePath))
                            File.Move(processingFilePath, failedFilePath, overwrite: true);
                    }
                    catch { }
                }
                finally
                {
                    _statusNotifier.RequestStatusUpdateIfNeeded();
                }
            });

        sw.Stop();
        _compressionLogger.Log($"Compressed batch of {batch.Count} files to {compressedExtension} in {sw.ElapsedMilliseconds} ms");

        var uploadParallelism = Math.Min(compressedFiles.Count, _options.MaxConcurrentUploads);

        _logger.LogDebug($"Starting upload of {compressedFiles.Count} compressed images with parallelism {uploadParallelism}.");
        await Parallel.ForEachAsync(
            compressedFiles,
            new ParallelOptions { MaxDegreeOfParallelism = uploadParallelism, CancellationToken = cancellationToken },
            async (tuple, ct) =>
            {
                var (fileName, compressedFilePath) = tuple;
                var failedPath = Path.Combine(_options.BasePath, _options.FailedFolder);

                await _uploadSemaphore.WaitAsync(ct);
                try
                {
                    UploadResult uploadResult = new UploadResult { Success = false };
                    int retryCount = 0;

                    while (!uploadResult.Success && retryCount < _options.MaxRetryAttempts)
                    {
                        uploadResult = await _uploadService.UploadImageAsync(
                            compressedFilePath,
                            fileName,
                            ct);

                        if (!uploadResult.Success)
                        {
                            retryCount++;
                            if (retryCount < _options.MaxRetryAttempts)
                            {
                                _logger.LogWarning(
                                    "Upload failed for {FileName}, retrying ({Retry}/{MaxRetries})",
                                    fileName, retryCount, _options.MaxRetryAttempts);
                                await Task.Delay(_options.UploadRetryDelayMs, ct);
                            }
                        }
                    }

                    if (uploadResult.Success)
                    {
                        await _updateHasuraService.UpdateProductImagesAsync(uploadResult.S3Key!, ct);
                        File.Delete(compressedFilePath);
                        _logger.LogDebug("Successfully processed and uploaded {FileName}", fileName);
                    }
                    else
                    {
                        var failedCompressedPath = Path.Combine(failedPath, fileName);
                        File.Move(compressedFilePath, failedCompressedPath, overwrite: true);
                        _logger.LogError(
                            "Upload failed for {FileName} after {Retries} attempts, moved to failed",
                            fileName, _options.MaxRetryAttempts);
                    }
                }
                finally
                {
                    _statusNotifier.RequestStatusUpdateIfNeeded();
                    _uploadSemaphore.Release();
                }
            });
    }

    public async Task UploadBatchForTestingAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var uploadResults = new ConcurrentBag<(long Size, long Time, int Retries)>();
        var uploadParallelism = Math.Min(batch.Count, _options.MaxConcurrentUploads);

        _logger.LogInformation("[Upload] Starting batch upload of {Count} files with parallelism {Parallelism}", batch.Count, uploadParallelism);
        _uploadLogger.LogSectionStart($"Batch Upload ({batch.Count} files)");

        await Parallel.ForEachAsync(
            batch,
            new ParallelOptions { MaxDegreeOfParallelism = uploadParallelism, CancellationToken = cancellationToken },
            async (fileInfo, ct) =>
            {
                var fileName = fileInfo.Name;
                var uploadableFilePath = fileInfo.FullName;
                var fileSize = fileInfo.Length;
                var failedPath = Path.Combine(_options.BasePath, _options.FailedFolder);

                await _uploadSemaphore.WaitAsync(ct);
                var itemSw = Stopwatch.StartNew();
                try
                {
                    UploadResult uploadResult = new UploadResult { Success = false };
                    int retryCount = 0;

                    while (!uploadResult.Success && retryCount < _options.MaxRetryAttempts)
                    {
                        uploadResult = await _uploadService.UploadImageAsync(uploadableFilePath, fileName, ct);

                        if (!uploadResult.Success)
                        {
                            retryCount++;
                            if (retryCount < _options.MaxRetryAttempts)
                            {
                                _logger.LogWarning("Upload retry {Retry}/{Max} for {File}", retryCount, _options.MaxRetryAttempts, fileName);
                                await Task.Delay(_options.UploadRetryDelayMs, ct);
                            }
                        }
                    }

                    itemSw.Stop();

                    if (uploadResult.Success)
                    {
                        await _updateHasuraService.UpdateProductImagesAsync(uploadResult.S3Key!, ct);
                        _uploadLogger.LogUploadResult(fileName, fileSize, itemSw.ElapsedMilliseconds, retryCount);
                        uploadResults.Add((fileSize, itemSw.ElapsedMilliseconds, retryCount));
                        File.Delete(uploadableFilePath);
                    }
                    else
                    {
                        _logger.LogError("Upload failed for {File} after maximum retries.", fileName);
                        var failedCompressedPath = Path.Combine(failedPath, fileName);
                        File.Move(uploadableFilePath, failedCompressedPath, overwrite: true);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unexpected error during upload of {File}", fileName);
                }
                finally
                {
                    _statusNotifier.RequestStatusUpdateIfNeeded();
                    _uploadSemaphore.Release();
                }
            });

        sw.Stop();

        if (uploadResults.Any())
        {
            var totalMB = uploadResults.Sum(r => r.Size) / 1024.0 / 1024.0;
            var avgTime = uploadResults.Average(r => r.Time);
            var totalRetries = uploadResults.Sum(r => r.Retries);
            _uploadLogger.LogUploadSummary(uploadResults.Count, totalMB, avgTime, totalRetries);
        }

        _logger.LogInformation("[Upload] Completed batch upload of {Count} files in {Time} ms", batch.Count, sw.ElapsedMilliseconds);
        _uploadLogger.Log($"Total Batch Upload time: {sw.ElapsedMilliseconds} ms", "TIMER");
        _uploadLogger.LogSectionEnd($"Batch Upload ({batch.Count} files)");
    }

    public async Task ProcessBatchForTestingWithoutUploadAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken)
    {
        _metricsLogger.LogSystemMetricsBanner($"Before batch ({batch.Count} files)");
        _metricsLogger.LogSystemMetrics(_metricsCollector.Collect());

        var sw = Stopwatch.StartNew();
        var results = new ConcurrentBag<CompressionResult>();
        var compressedExtension = ".jpg";

        _logger.LogInformation("[Processing] Starting batch compression test for {Count} files to {Extension}", batch.Count, compressedExtension);
        _compressionLogger.LogSectionStart($"Batch Processing Test: {compressedExtension} ({batch.Count} files)");

        var maxParallelism = Math.Min(batch.Count, _options.MaxConcurrentCompressions);

        await Parallel.ForEachAsync(
            batch,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallelism, CancellationToken = cancellationToken },
            async (fileInfo, ct) =>
            {
                var processingPath = Path.Combine(_options.BasePath, _options.ProcessingFolder);
                var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
                var uploadablePath = Path.Combine(_options.BasePath, _options.UploadableFolder);
                var failedPath = Path.Combine(_options.BasePath, _options.FailedFolder);

                var originalFileName = fileInfo.Name;
                var compressedFileName = Path.GetFileNameWithoutExtension(originalFileName) + compressedExtension;
                var processingFilePath = Path.Combine(processingPath, originalFileName);
                var compressedFilePath = Path.Combine(compressedPath, compressedFileName);
                var uploadableFilePath = Path.Combine(uploadablePath, compressedFileName);
                var failedFilePath = Path.Combine(failedPath, originalFileName);

                try
                {
                    if (!fileInfo.Exists) return;

                    File.Move(fileInfo.FullName, processingFilePath, overwrite: true);
                    _statusNotifier.RequestStatusUpdateIfNeeded();

                    await _compressionSemaphore.WaitAsync(ct);
                    var itemSw = Stopwatch.StartNew();
                    try
                    {
                        bool success = await _compressionService.CompressToJpegAsync(
                            processingFilePath,
                            compressedFilePath,
                            _options.CompressionQuality,
                            _options.TransparencyBackground,
                            ct);

                        itemSw.Stop();

                        if (!success)
                        {
                            _logger.LogWarning("Compression service returned failure for {File}", originalFileName);
                            File.Move(processingFilePath, failedFilePath, overwrite: true);
                            return;
                        }

                        var compressedFileInfo = new FileInfo(compressedFilePath);
                        var result = new CompressionResult
                        {
                            OriginalFileName = originalFileName,
                            Format = "JPEG",
                            OriginalSize = fileInfo.Length,
                            CompressedSize = compressedFileInfo.Length,
                            CompressionTimeMs = itemSw.ElapsedMilliseconds,
                            Distance = 0,
                            Effort = 0,
                            Modular = false
                        };

                        results.Add(result);

                        _compressionLogger.LogCompressionResult(
                            result.OriginalFileName,
                            result.Format,
                            result.Distance,
                            result.Effort,
                            result.Modular,
                            result.OriginalSize,
                            result.CompressedSize,
                            result.CompressionTimeMs
                        );

                        File.Delete(processingFilePath);

                        if (!await TryMoveFileAsync(compressedFilePath, uploadableFilePath, ct))
                        {
                            _logger.LogWarning("Could not move {File} to Uploadable after retries, skipping", originalFileName);
                            return;
                        }
                    }
                    finally
                    {
                        _compressionSemaphore.Release();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error compressing {FileName}", originalFileName);
                    if (File.Exists(processingFilePath))
                        File.Move(processingFilePath, failedFilePath, overwrite: true);
                }
                finally
                {
                    _statusNotifier.RequestStatusUpdateIfNeeded();
                }
            });

        sw.Stop();

        _metricsLogger.LogSystemMetricsBanner($"After batch ({batch.Count} files)");
        _metricsLogger.LogSystemMetrics(_metricsCollector.Collect());

        if (results.Any())
        {
            var count = results.Count;
            var avgRatio = results.Average(r => (double)r.CompressedSize / r.OriginalSize * 100);
            var avgTime = results.Average(r => r.CompressionTimeMs);
            var savedMB = results.Sum(r => r.OriginalSize - r.CompressedSize) / 1024.0 / 1024.0;

            _compressionLogger.LogCompressionSummary("JPEG-Test-Batch", count, avgRatio, avgTime, savedMB);
        }

        _logger.LogInformation("[Processing] Completed batch compression test for {Count} files to {Extension} in {Time} ms", batch.Count, compressedExtension, sw.ElapsedMilliseconds);
        _compressionLogger.Log($"Total Batch Test time: {sw.ElapsedMilliseconds} ms", "TIMER");
        _compressionLogger.LogSectionEnd($"Batch Processing Test: {compressedExtension} ({batch.Count} files)");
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
                        _logger.LogWarning("Could not move {File} to processing after retries, skipping", originalFileName);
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

                        _compressionLogger.LogCompressionResult(
                            result!.OriginalFileName,
                            result.Format,
                            result.Distance,
                            result.Effort,
                            result.Modular,
                            result.OriginalSize,
                            result.CompressedSize,
                            result.CompressionTimeMs
                        );
                    }

                    File.Delete(processingFilePath);

                    if (formatResults.Count > 0)
                    {
                        var best = formatResults.OrderBy(r => r.CompressedSize).First();
                        var summary = formatResults.Select(r =>
                            $"{r.Format} (d={r.Distance} e={r.Effort} m={r.Modular}): {r.CompressedSize / 1024.0:F1}KB ({(double)r.CompressedSize / r.OriginalSize * 100:F1}%)");

                        _logger.LogInformation(
                            "Compared {File} ({Size:F1}KB) – Best: {Best} – All: {All}",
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

            _compressionLogger.LogCompressionSummary(
                group.Key,
                count,
                avgRatio,
                avgTime,
                savedMB
            );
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