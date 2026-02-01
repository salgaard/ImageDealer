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

        await Parallel.ForEachAsync(
            batch,
            new ParallelOptions { MaxDegreeOfParallelism = batch.Count, CancellationToken = cancellationToken },
            async (fileInfo, ct) =>
            {
                var processingPath = Path.Combine(_options.BasePath, _options.ProcessingFolder);
                var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
                var failedPath = Path.Combine(_options.BasePath, _options.FailedFolder);

                var originalFileName = fileInfo.Name;

                var compressedFileName =
                    Path.GetFileNameWithoutExtension(originalFileName) + ".jpg";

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
                        var success = await _compressionService.CompressToJpegAsync(
                            processingFilePath,
                            compressedFilePath,
                            _options.CompressionQuality,
                            fileInfo.Length,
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
            });

        sw.Stop();

        _performanceLogger.Log($"Compressed batch of {batch.Count} files in {sw.ElapsedMilliseconds} ms");

        await Parallel.ForEachAsync(
            compressedFiles,
            new ParallelOptions { MaxDegreeOfParallelism = batch.Count, CancellationToken = cancellationToken },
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
}
