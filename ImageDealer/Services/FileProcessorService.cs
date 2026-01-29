using ImageDealer.Models;

namespace ImageDealer.Services
{
    public interface IFileProcessorService
    {
        Task ProcessFilesAsync(CancellationToken cancellationToken);
        void InitializeFolders();
    }

    public sealed class FileProcessorService : IFileProcessorService
    {
        private readonly ImageDealerOptions _options;
        private readonly IImageCompressionService _compressionService;
        private readonly IS3UploadService _uploadService;
        private readonly ILogger<FileProcessorService> _logger;
        private readonly SemaphoreSlim _compressionSemaphore;
        private readonly SemaphoreSlim _uploadSemaphore;

        public FileProcessorService(
            ImageDealerOptions options,
            IImageCompressionService compressionService,
            IS3UploadService uploadService,
            ILogger<FileProcessorService> logger)
        {
            _options = options;
            _compressionService = compressionService;
            _uploadService = uploadService;
            _logger = logger;
            _compressionSemaphore = new SemaphoreSlim(options.MaxConcurrentCompressions);
            _uploadSemaphore = new SemaphoreSlim(options.MaxConcurrentUploads);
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

        public async Task ProcessFilesAsync(CancellationToken cancellationToken)
        {
            var incomingPath = Path.Combine(_options.BasePath, _options.IncomingFolder);
            var processingPath = Path.Combine(_options.BasePath, _options.ProcessingFolder);
            var compressedPath = Path.Combine(_options.BasePath, _options.CompressedFolder);
            var failedPath = Path.Combine(_options.BasePath, _options.FailedFolder);

            // Check if incoming folder exists
            if (!Directory.Exists(incomingPath))
            {
                return;
            }

            // Get image files from incoming folder
            var imageExtensions = new[] { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif" };
            var files = Directory.GetFiles(incomingPath)
                .Where(f => imageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .ToList();

            if (files.Count == 0)
            {
                return;
            }

            _logger.LogDebug("Found {Count} files to process", files.Count);

            foreach (var filePath in files)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;

                var fileName = Path.GetFileName(filePath);
                var processingFilePath = Path.Combine(processingPath, fileName);
                var compressedFilePath = Path.Combine(compressedPath, fileName);
                var failedFilePath = Path.Combine(failedPath, fileName);

                try
                {
                    // Atomically move to processing
                    // Check if file still exists (might have been processed by another instance)
                    if (!File.Exists(filePath))
                    {
                        _logger.LogDebug("File {FileName} no longer exists, skipping", fileName);
                        continue;
                    }

                    File.Move(filePath, processingFilePath, overwrite: true);
                    _logger.LogDebug("Moved {FileName} to processing", fileName);

                    // Compress image
                    await _compressionSemaphore.WaitAsync(cancellationToken);
                    try
                    {
                        var compressionSuccess = await _compressionService.CompressImageAsync(
                            processingFilePath,
                            compressedFilePath,
                            _options.CompressionQuality,
                            cancellationToken);

                        if (!compressionSuccess)
                        {
                            File.Move(processingFilePath, failedFilePath, overwrite: true);
                            _logger.LogWarning("Compression failed for {FileName}, moved to failed", fileName);
                            continue;
                        }

                        // Delete original from processing
                        File.Delete(processingFilePath);
                    }
                    finally
                    {
                        _compressionSemaphore.Release();
                    }

                    // Upload to S3
                    await _uploadSemaphore.WaitAsync(cancellationToken);
                    try
                    {
                        var uploadSuccess = false;
                        var retryCount = 0;

                        while (!uploadSuccess && retryCount < _options.MaxRetryAttempts)
                        {
                            uploadSuccess = await _uploadService.UploadImageAsync(
                                compressedFilePath,
                                fileName,
                                cancellationToken);

                            if (!uploadSuccess)
                            {
                                retryCount++;
                                if (retryCount < _options.MaxRetryAttempts)
                                {
                                    _logger.LogWarning("Upload failed for {FileName}, retrying ({Retry}/{MaxRetries})",
                                        fileName, retryCount, _options.MaxRetryAttempts);
                                    await Task.Delay(_options.UploadRetryDelayMs, cancellationToken);
                                }
                            }
                        }

                        if (uploadSuccess)
                        {
                            // Delete compressed file after successful upload
                            File.Delete(compressedFilePath);
                            _logger.LogInformation("Successfully processed and uploaded {FileName}", fileName);
                        }
                        else
                        {
                            // Move to failed if upload fails after retries
                            var failedCompressedPath = Path.Combine(failedPath, fileName);
                            File.Move(compressedFilePath, failedCompressedPath, overwrite: true);
                            _logger.LogError("Upload failed for {FileName} after {Retries} attempts, moved to failed",
                                fileName, _options.MaxRetryAttempts);
                        }
                    }
                    finally
                    {
                        _uploadSemaphore.Release();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error processing {FileName}", fileName);
                    try
                    {
                        // Try to move to failed
                        if (File.Exists(processingFilePath))
                        {
                            File.Move(processingFilePath, failedFilePath, overwrite: true);
                        }
                        else if (File.Exists(compressedFilePath))
                        {
                            File.Move(compressedFilePath, failedFilePath, overwrite: true);
                        }
                    }
                    catch (Exception moveEx)
                    {
                        _logger.LogError(moveEx, "Failed to move {FileName} to failed folder", fileName);
                    }
                }
            }
        }
    }
}
