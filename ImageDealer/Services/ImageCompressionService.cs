using ImageDealer.Logging;
using NetVips;
using System.Diagnostics;

namespace ImageDealer.Services
{
    public interface IImageCompressionService
    {
        Task<bool> CompressToJpegAsync(
            string sourcePath,
            string destinationPath,
            int quality,
            long originalFileSize,
            double[]? transparencyBackground,
            CancellationToken cancellationToken);

        Task<bool> CompressToJpegXLLossyAsync(
            string sourcePath,
            string destinationPath,
            int quality,
            long originalFileSize,
            double[]? transparencyBackground,
            CancellationToken cancellationToken);

        Task<bool> CompressToJpegXLLosslessAsync(
            string sourcePath,
            string destinationPath,
            long originalFileSize,
            CancellationToken cancellationToken);
    }

    public sealed class ImageCompressionService : IImageCompressionService, IDisposable
    {
        private readonly ILogger<ImageCompressionService> _logger;
        private bool _disposed;
        private readonly FileLogger _performanceLogger;

        public ImageCompressionService(ILogger<ImageCompressionService> logger, FileLogger perfLogger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _performanceLogger = perfLogger;

            ModuleInitializer.VipsInitialize();
        }

        public async Task<bool> CompressToJpegAsync(
            string sourcePath,
            string destinationPath,
            int quality,
            long originalFileSize,
            double[]? transparencyBackground,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
                throw new ArgumentException("Source path cannot be null or empty.", nameof(sourcePath));

            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("Destination path cannot be null or empty.", nameof(destinationPath));

            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("Source image file not found.", sourcePath);

            var destinationDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destinationDir) && !Directory.Exists(destinationDir))
            {
                Directory.CreateDirectory(destinationDir);
            }

            return await Task.Run(() =>
            {
                try
                {
                    var sw = Stopwatch.StartNew();

                    cancellationToken.ThrowIfCancellationRequested();

                    var clampedQuality = Math.Clamp(quality, 1, 100);

                    using var image = Image.NewFromFile(sourcePath, access: Enums.Access.Sequential);

                    cancellationToken.ThrowIfCancellationRequested();

                    Image processedImage = image;
                    bool needsDisposal = false;

                    try
                    {
                        bool hasAlpha = image.HasAlpha();

                        _logger.LogDebug(
                            "Processing image for JPEG: {Source} ({Width}x{Height}, Bands: {Bands}, HasAlpha: {HasAlpha})",
                            sourcePath, image.Width, image.Height, image.Bands, hasAlpha);

                        // JPEG doesn't support alpha, must flatten if alpha exists
                        if (hasAlpha)
                        {
                            var background = transparencyBackground ?? new double[] { 255, 255, 255 };
                            processedImage = image.Flatten(background: background);
                            needsDisposal = true;

                            _logger.LogDebug("Flattened alpha channel onto RGB({R}, {G}, {B}) background",
                                background[0], background[1], background[2]);
                        }

                        cancellationToken.ThrowIfCancellationRequested();

                        processedImage.Jpegsave(destinationPath,
                            q: clampedQuality,
                            subsampleMode: Enums.ForeignSubsample.Off,
                            optimizeCoding: true,
                            keep: Enums.ForeignKeep.None,
                            interlace: false
                        );

                        var fileInfo = new FileInfo(destinationPath);

                        _logger.LogDebug(
                            "Compressed image to JPEG: {Source} -> {Destination} " +
                            "({Width}x{Height}, Quality: {Quality}, Output: {Size} bytes)",
                            sourcePath, destinationPath, image.Width, image.Height,
                            clampedQuality, fileInfo.Length);

                        sw.Stop();

                        _performanceLogger.Log(
                            $"JPEG compression took {sw.ElapsedMilliseconds} ms for file {Path.GetFileName(sourcePath)} -> {fileInfo.Name}... file size {originalFileSize} -> {fileInfo.Length}");

                        return true;
                    }
                    finally
                    {
                        if (needsDisposal && processedImage != null)
                        {
                            processedImage.Dispose();
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("JPEG compression cancelled: {Source}", sourcePath);
                    throw;
                }
                catch (VipsException ex)
                {
                    _logger.LogError(ex, "NetVips error compressing image to JPEG: {Source}", sourcePath);
                    return false;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to compress image to JPEG: {Source}", sourcePath);
                    return false;
                }
            }, cancellationToken);
        }

        public async Task<bool> CompressToJpegXLLosslessAsync(
            string sourcePath,
            string destinationPath,
            long originalFileSize,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
                throw new ArgumentException("Source path cannot be null or empty.", nameof(sourcePath));
            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("Destination path cannot be null or empty.", nameof(destinationPath));
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("Source image file not found.", sourcePath);

            var destinationDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destinationDir) && !Directory.Exists(destinationDir))
            {
                Directory.CreateDirectory(destinationDir);
            }

            return await Task.Run(() =>
            {
                try
                {
                    var sw = Stopwatch.StartNew();
                    cancellationToken.ThrowIfCancellationRequested();

                    using var image = Image.NewFromFile(sourcePath, access: Enums.Access.Sequential);
                    cancellationToken.ThrowIfCancellationRequested();

                    bool hasAlpha = image.HasAlpha();
                    _logger.LogDebug(
                        "Processing image for lossless JPEG-XL: {Source} ({Width}x{Height}, Bands: {Bands}, HasAlpha: {HasAlpha})",
                        sourcePath, image.Width, image.Height, image.Bands, hasAlpha);

                    // Lossless compression - preserves all image data including alpha
                    image.Jxlsave(destinationPath,
                        lossless: true,
                        effort: 7,
                        keep: Enums.ForeignKeep.None
                    );

                    var fileInfo = new FileInfo(destinationPath);
                    _logger.LogDebug(
                        "Compressed image to lossless JPEG-XL: {Source} -> {Destination} " +
                        "({Width}x{Height}, Output: {Size} bytes)",
                        sourcePath, destinationPath, image.Width, image.Height, fileInfo.Length);

                    sw.Stop();
                    _performanceLogger.Log(
                        $"Lossless JPEG-XL compression took {sw.ElapsedMilliseconds} ms for file {Path.GetFileName(sourcePath)} -> {fileInfo.Name}... file size {originalFileSize} -> {fileInfo.Length}");

                    return true;
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("Lossless JPEG-XL compression cancelled: {Source}", sourcePath);
                    throw;
                }
                catch (VipsException ex)
                {
                    _logger.LogError(ex, "NetVips error compressing image to lossless JPEG-XL: {Source}", sourcePath);
                    return false;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to compress image to lossless JPEG-XL: {Source}", sourcePath);
                    return false;
                }
            }, cancellationToken);
        }

        public async Task<bool> CompressToJpegXLLossyAsync(
            string sourcePath,
            string destinationPath,
            int quality,
            long originalFileSize,
            double[]? transparencyBackground,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
                throw new ArgumentException("Source path cannot be null or empty.", nameof(sourcePath));
            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("Destination path cannot be null or empty.", nameof(destinationPath));
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("Source image file not found.", sourcePath);

            var destinationDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destinationDir) && !Directory.Exists(destinationDir))
            {
                Directory.CreateDirectory(destinationDir);
            }

            return await Task.Run(() =>
            {
                try
                {
                    var sw = Stopwatch.StartNew();
                    cancellationToken.ThrowIfCancellationRequested();

                    var clampedQuality = Math.Clamp(quality, 1, 100);

                    using var image = Image.NewFromFile(sourcePath, access: Enums.Access.Sequential);
                    cancellationToken.ThrowIfCancellationRequested();

                    Image processedImage = image;
                    bool needsDisposal = false;

                    try
                    {
                        bool hasAlpha = image.HasAlpha();
                        _logger.LogDebug(
                            "Processing image for lossy JPEG-XL: {Source} ({Width}x{Height}, Bands: {Bands}, HasAlpha: {HasAlpha})",
                            sourcePath, image.Width, image.Height, image.Bands, hasAlpha);

                        // Optionally flatten alpha channel (null = preserve transparency)
                        if (hasAlpha && transparencyBackground != null)
                        {
                            processedImage = image.Flatten(background: transparencyBackground);
                            needsDisposal = true;
                            _logger.LogDebug("Flattened alpha channel onto RGB({R}, {G}, {B}) background",
                                transparencyBackground[0], transparencyBackground[1], transparencyBackground[2]);
                        }
                        else if (hasAlpha)
                        {
                            _logger.LogDebug("Preserving alpha channel in JPEG-XL output");
                        }

                        cancellationToken.ThrowIfCancellationRequested();

                        // Convert quality (1-100) to distance (0.0-15.0)
                        // Quality 100 -> distance 0.0 (perceptually lossless)
                        // Quality 1 -> distance 15.0 (low quality)
                        double distance = (100 - clampedQuality) * 15.0 / 99.0;

                        processedImage.Jxlsave(destinationPath,
                            distance: distance,
                            effort: 7,
                            keep: Enums.ForeignKeep.None
                        );

                        var fileInfo = new FileInfo(destinationPath);
                        _logger.LogDebug(
                            "Compressed image to lossy JPEG-XL: {Source} -> {Destination} " +
                            "({Width}x{Height}, Quality: {Quality}, Distance: {Distance:F2}, Output: {Size} bytes)",
                            sourcePath, destinationPath, image.Width, image.Height,
                            clampedQuality, distance, fileInfo.Length);

                        sw.Stop();
                        _performanceLogger.Log(
                            $"Lossy JPEG-XL compression took {sw.ElapsedMilliseconds} ms for file {Path.GetFileName(sourcePath)} -> {fileInfo.Name}... file size {originalFileSize} -> {fileInfo.Length}");

                        return true;
                    }
                    finally
                    {
                        if (needsDisposal && processedImage != null)
                        {
                            processedImage.Dispose();
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("Lossy JPEG-XL compression cancelled: {Source}", sourcePath);
                    throw;
                }
                catch (VipsException ex)
                {
                    _logger.LogError(ex, "NetVips error compressing image to lossy JPEG-XL: {Source}", sourcePath);
                    return false;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to compress image to lossy JPEG-XL: {Source}", sourcePath);
                    return false;
                }
            }, cancellationToken);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
        }
    }

    internal static class ModuleInitializer
    {
        private static bool _initialized = false;
        private static readonly object _lock = new object();

        public static void VipsInitialize()
        {
            if (_initialized)
                return;

            lock (_lock)
            {
                if (_initialized)
                    return;

                NetVips.NetVips.Concurrency = 0;

                _initialized = true;
            }
        }
    }
}