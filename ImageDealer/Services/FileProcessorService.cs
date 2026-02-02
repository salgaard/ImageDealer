using ImageDealer.Logging;
using ImageDealer.Models;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace ImageDealer.Services;

public interface IFileProcessorService
{
    void InitializeFolders();
    IReadOnlyList<FileInfo> GetNextBatch(int batchSize);
    Task ProcessBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);
    Task ProcessBatchWithAllFormatsAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken);
}

public sealed class FileProcessorService : IFileProcessorService
{
    private readonly ImageDealerOptions _options;
    private readonly IImageCompressionService _compressionService;
    private readonly IS3UploadService _uploadService;
    private readonly ILogger<FileProcessorService> _logger;
    private readonly SemaphoreSlim _compressionSemaphore;
    private readonly SemaphoreSlim _uploadSemaphore;
    private readonly FileLogger _performanceLogger;

    public FileProcessorService(
        ImageDealerOptions options,
        IImageCompressionService compressionService,
        IS3UploadService uploadService,
        ILogger<FileProcessorService> logger,
        FileLogger performanceLogger)
    {
        _options = options;
        _compressionService = compressionService;
        _uploadService = uploadService;
        _logger = logger;

        _compressionSemaphore = new SemaphoreSlim(options.MaxConcurrentCompressions);
        _uploadSemaphore = new SemaphoreSlim(options.MaxConcurrentUploads);
        _performanceLogger = performanceLogger;
    }

    public void InitializeFolders()
    {
        var basePath = _options.BasePath;
        Directory.CreateDirectory(Path.Combine(basePath, _options.IncomingFolder));
        Directory.CreateDirectory(Path.Combine(basePath, _options.ProcessingFolder));
        Directory.CreateDirectory(Path.Combine(basePath, _options.CompressedFolder));
        Directory.CreateDirectory(Path.Combine(basePath, _options.FailedFolder));

        _logger.LogInformation("Initialized folders at {BasePath}", basePath);
    }

    public IReadOnlyList<FileInfo> GetNextBatch(int batchSize)
    {
        var incomingPath = Path.Combine(_options.BasePath, _options.IncomingFolder);
        if (!Directory.Exists(incomingPath))
            return Array.Empty<FileInfo>();

        var imageExtensions = new[] { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif" };

        var files = new DirectoryInfo(incomingPath)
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

    public async Task ProcessBatchAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var compressedFiles = new ConcurrentBag<(string FileName, string CompressedPath)>();

        var maxParallelism = Math.Min(batch.Count, _options.MaxConcurrentCompressions);

        await Parallel.ForEachAsync(
            batch,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallelism, CancellationToken = cancellationToken },
            async (fileInfo, ct) =>
            {
                var processingPath = Path.Combine(_options.BasePath, _options.ProcessingFolder);
                var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
                var failedPath = Path.Combine(_options.BasePath, _options.FailedFolder);

                var originalFileName = fileInfo.Name;

                var extension = _options.CompressionFormat switch
                {
                    CompressionFormat.Jpeg => ".jpg",
                    CompressionFormat.JpegXLLossy => ".jxl",
                    CompressionFormat.JpegXLLossless => ".jxl",
                    _ => ".jpg"
                };

                var compressedFileName = Path.GetFileNameWithoutExtension(originalFileName) + extension;
                var processingFilePath = Path.Combine(processingPath, originalFileName);
                var compressedFilePath = Path.Combine(compressedPath, compressedFileName);
                var failedFilePath = Path.Combine(failedPath, originalFileName);

                try
                {
                    if (!fileInfo.Exists) return;

                    File.Move(fileInfo.FullName, processingFilePath, overwrite: true);
                    _logger.LogDebug("Moved {FileName} to processing", originalFileName);

                    await _compressionSemaphore.WaitAsync(ct);
                    try
                    {
                        bool success = _options.CompressionFormat switch
                        {
                            CompressionFormat.Jpeg => await _compressionService.CompressToJpegAsync(
                                processingFilePath,
                                compressedFilePath,
                                _options.CompressionQuality,
                                fileInfo.Length,
                                _options.TransparencyBackground,
                                ct),

                            CompressionFormat.JpegXLLossy => await _compressionService.CompressToJpegXLLossyAsync(
                                processingFilePath,
                                compressedFilePath,
                                _options.CompressionQuality,
                                fileInfo.Length,
                                _options.TransparencyBackground,
                                ct),

                            CompressionFormat.JpegXLLossless => await _compressionService.CompressToJpegXLLosslessAsync(
                                processingFilePath,
                                compressedFilePath,
                                fileInfo.Length,
                                ct),

                            _ => throw new InvalidOperationException($"Unsupported format: {_options.CompressionFormat}")
                        };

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
            });

        sw.Stop();
        _performanceLogger.Log($"Compressed batch of {batch.Count} files to {_options.CompressionFormat} in {sw.ElapsedMilliseconds} ms");

        var uploadParallelism = Math.Min(compressedFiles.Count, _options.MaxConcurrentUploads);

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
                    bool uploadSuccess = false;
                    int retryCount = 0;

                    while (!uploadSuccess && retryCount < _options.MaxRetryAttempts)
                    {
                        uploadSuccess = await _uploadService.UploadImageAsync(
                            compressedFilePath,
                            fileName,
                            ct);

                        if (!uploadSuccess)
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

                    if (uploadSuccess)
                    {
                        File.Delete(compressedFilePath);
                        _logger.LogInformation("Successfully processed and uploaded {FileName}", fileName);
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
                    _uploadSemaphore.Release();
                }
            });
    }

    public async Task ProcessBatchWithAllFormatsAsync(IReadOnlyList<FileInfo> batch, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var results = new ConcurrentBag<CompressionResult>();

        await Parallel.ForEachAsync(
            batch,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _options.MaxConcurrentCompressions / 3), CancellationToken = cancellationToken },
            async (fileInfo, ct) =>
            {
                var processingPath = Path.Combine(_options.BasePath, _options.ProcessingFolder);
                var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
                var failedPath = Path.Combine(_options.BasePath, _options.FailedFolder);

                var originalFileName = fileInfo.Name;
                var baseFileName = Path.GetFileNameWithoutExtension(originalFileName);
                var processingFilePath = Path.Combine(processingPath, originalFileName);

                var formatResults = new List<CompressionResult>();

                try
                {
                    if (!fileInfo.Exists) return;

                    File.Move(fileInfo.FullName, processingFilePath, overwrite: true);
                    _logger.LogDebug("Moved {FileName} to processing for format comparison", originalFileName);

                    var compressionTasks = new[]
                    {
                        CompressToFormatAsync("JPEG", processingFilePath,
                            Path.Combine(compressedPath, $"{baseFileName}_jpeg.jpg"),
                            fileInfo, ct),
                        CompressToFormatAsync("JPEG-XL Lossy", processingFilePath,
                            Path.Combine(compressedPath, $"{baseFileName}_jxl_lossy.jxl"),
                            fileInfo, ct),
                        CompressToFormatAsync("JPEG-XL Lossless", processingFilePath,
                            Path.Combine(compressedPath, $"{baseFileName}_jxl_lossless.jxl"),
                            fileInfo, ct)
                    };

                    var completedResults = await Task.WhenAll(compressionTasks);

                    foreach (var result in completedResults.Where(r => r != null))
                    {
                        formatResults.Add(result!);
                        results.Add(result!);
                    }

                    if (File.Exists(processingFilePath))
                    {
                        File.Delete(processingFilePath);
                    }

                    if (formatResults.Count > 0)
                    {
                        var bestResult = formatResults.OrderBy(r => r.CompressedSize).First();
                        var savings = formatResults.Select(r =>
                            $"{r.Format}: {r.CompressedSize / 1024.0:F1}KB ({(double)r.CompressedSize / r.OriginalSize * 100:F1}%)").ToList();

                        _logger.LogInformation(
                            "Compared formats for {FileName} ({OriginalSize:F1}KB) - Best: {BestFormat} - All: {AllResults}",
                            originalFileName,
                            fileInfo.Length / 1024.0,
                            bestResult.Format,
                            string.Join(", ", savings));
                    }

                    foreach (var result in formatResults)
                    {
                        try
                        {
                            if (File.Exists(result.FilePath))
                            {
                                File.Delete(result.FilePath);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Failed to delete test file {FilePath}", result.FilePath);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error testing compression formats for {FileName}", originalFileName);
                    try
                    {
                        if (File.Exists(processingFilePath))
                            File.Move(processingFilePath, Path.Combine(failedPath, originalFileName), overwrite: true);
                    }
                    catch { }
                }
            });

        sw.Stop();

        if (results.Any())
        {
            _performanceLogger.Log($"=== Compression Format Comparison for {batch.Count} files ===");

            var grouped = results.GroupBy(r => r.Format).OrderBy(g => g.Average(r => r.CompressionTimeMs));

            foreach (var group in grouped)
            {
                var count = group.Count();
                var avgCompressionRatio = group.Average(r => (double)r.CompressedSize / r.OriginalSize * 100);
                var avgTime = group.Average(r => r.CompressionTimeMs);
                var totalOriginal = group.Sum(r => r.OriginalSize);
                var totalCompressed = group.Sum(r => r.CompressedSize);
                var totalSaved = totalOriginal - totalCompressed;
                var totalSavedPercent = (double)totalSaved / totalOriginal * 100;

                _performanceLogger.Log(
                    $"{group.Key,-20} | Files: {count,3} | Avg Ratio: {avgCompressionRatio,6:F2}% | " +
                    $"Avg Time: {avgTime,6:F0}ms | Total Saved: {totalSaved / 1024.0 / 1024.0,8:F2} MB ({totalSavedPercent:F1}%)");
            }

            _performanceLogger.Log($"");
            _performanceLogger.Log($"Total test time: {sw.ElapsedMilliseconds} ms");
            _performanceLogger.Log($"Successful compressions: {results.Count} / {batch.Count * 3} attempts");
            _performanceLogger.Log("=== End Comparison ===");
        }
    }

    private async Task<CompressionResult?> CompressToFormatAsync(
        string format,
        string sourcePath,
        string destinationPath,
        FileInfo originalFile,
        CancellationToken ct)
    {
        await _compressionSemaphore.WaitAsync(ct);
        try
        {
            var sw = Stopwatch.StartNew();
            bool success;

            switch (format)
            {
                case "JPEG":
                    success = await _compressionService.CompressToJpegAsync(
                        sourcePath,
                        destinationPath,
                        _options.CompressionQuality,
                        originalFile.Length,
                        _options.TransparencyBackground,
                        ct);
                    break;

                case "JPEG-XL Lossy":
                    success = await _compressionService.CompressToJpegXLLossyAsync(
                        sourcePath,
                        destinationPath,
                        _options.CompressionQuality,
                        originalFile.Length,
                        _options.TransparencyBackground,
                        ct);
                    break;

                case "JPEG-XL Lossless":
                    success = await _compressionService.CompressToJpegXLLosslessAsync(
                        sourcePath,
                        destinationPath,
                        originalFile.Length,
                        ct);
                    break;

                default:
                    return null;
            }

            sw.Stop();

            if (success && File.Exists(destinationPath))
            {
                return new CompressionResult
                {
                    OriginalFileName = originalFile.Name,
                    Format = format,
                    OriginalSize = originalFile.Length,
                    CompressedSize = new FileInfo(destinationPath).Length,
                    CompressionTimeMs = sw.ElapsedMilliseconds,
                    FilePath = destinationPath,
                    Success = true
                };
            }

            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{Format} compression failed for {FileName}", format, originalFile.Name);
            return null;
        }
        finally
        {
            _compressionSemaphore.Release();
        }
    }

    private class CompressionResult
    {
        public string OriginalFileName { get; set; } = string.Empty;
        public string Format { get; set; } = string.Empty;
        public long OriginalSize { get; set; }
        public long CompressedSize { get; set; }
        public long CompressionTimeMs { get; set; }
        public string FilePath { get; set; } = string.Empty;
        public bool Success { get; set; }
    }
}