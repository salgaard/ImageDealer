using NetVips;

namespace ImageDealer.Services
{
    public interface IImageCompressionService
    {
        Task<bool> CompressImageAsync(string sourcePath, string destinationPath, int quality, CancellationToken cancellationToken);
        Task<bool> CompressImageAsync(string sourcePath, string destinationPath, int quality, JpegSubsample subsampling, CancellationToken cancellationToken);
        Task<bool> CompressImageAsync(string sourcePath, string destinationPath, int quality, JpegSubsample subsampling, double[] transparencyBackground, CancellationToken cancellationToken);
    }

    public enum JpegSubsample
    {
        /// <summary>
        /// 4:4:4 - No subsampling, best quality for graphics/screenshots (larger files)
        /// </summary>
        None,

        /// <summary>
        /// 4:2:0 - Standard subsampling, good for photos (smaller files)
        /// </summary>
        Standard
    }

    public sealed class ImageCompressionService : IImageCompressionService, IDisposable
    {
        private readonly ILogger<ImageCompressionService> _logger;
        private bool _disposed;

        public ImageCompressionService(ILogger<ImageCompressionService> logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            // Initialize NetVips - only needs to be done once
            // NetVips handles multi-threading automatically
            ModuleInitializer.VipsInitialize();
        }

        public Task<bool> CompressImageAsync(string sourcePath, string destinationPath, int quality, CancellationToken cancellationToken)
        {
            // Default to no subsampling (4:4:4) for PNG (typically graphics/screenshots)
            return CompressImageAsync(sourcePath, destinationPath, quality, JpegSubsample.None, cancellationToken);
        }

        public Task<bool> CompressImageAsync(
            string sourcePath,
            string destinationPath,
            int quality,
            JpegSubsample subsampling,
            CancellationToken cancellationToken)
        {
            // Default to white background for transparency [R, G, B]
            return CompressImageAsync(sourcePath, destinationPath, quality, subsampling, new double[] { 255, 255, 255 }, cancellationToken);
        }

        public async Task<bool> CompressImageAsync(
            string sourcePath,
            string destinationPath,
            int quality,
            JpegSubsample subsampling,
            double[] transparencyBackground,
            CancellationToken cancellationToken)
        {
            // Input validation
            if (string.IsNullOrWhiteSpace(sourcePath))
                throw new ArgumentException("Source path cannot be null or empty.", nameof(sourcePath));

            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("Destination path cannot be null or empty.", nameof(destinationPath));

            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("Source image file not found.", sourcePath);

            // Ensure destination directory exists
            var destinationDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destinationDir) && !Directory.Exists(destinationDir))
            {
                Directory.CreateDirectory(destinationDir);
            }

            return await Task.Run(() =>
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // Clamp quality to valid range (1-100)
                    var clampedQuality = Math.Clamp(quality, 1, 100);

                    // Load image using NetVips (supports PNG, JPEG, WebP, TIFF, etc.)
                    using var image = Image.NewFromFile(sourcePath, access: Enums.Access.Sequential);

                    cancellationToken.ThrowIfCancellationRequested();

                    Image processedImage = image;
                    bool needsDisposal = false;

                    try
                    {
                        // Check if image has alpha channel
                        bool hasAlpha = image.HasAlpha();

                        _logger.LogDebug(
                            "Processing image: {Source} ({Width}x{Height}, Bands: {Bands}, HasAlpha: {HasAlpha})",
                            sourcePath, image.Width, image.Height, image.Bands, hasAlpha);

                        // Handle transparency by flattening onto background color
                        if (hasAlpha)
                        {
                            // Flatten removes alpha channel by compositing onto background color
                            // background expects [R, G, B] values (0-255)
                            processedImage = image.Flatten(background: transparencyBackground);
                            needsDisposal = true;

                            _logger.LogDebug("Flattened alpha channel onto RGB({R}, {G}, {B}) background",
                                transparencyBackground[0], transparencyBackground[1], transparencyBackground[2]);
                        }

                        cancellationToken.ThrowIfCancellationRequested();

                        // Map our enum to NetVips subsample setting
                        // NetVips uses "on" for 4:2:0 and "off" for 4:4:4
                        bool subsampleOn = subsampling == JpegSubsample.Standard;

                        // Save as JPEG with specified quality and subsampling
                        processedImage.Jpegsave(destinationPath,

                            q: clampedQuality,                   // Quality 1-100
                            subsampleMode: subsampleOn           // 4:2:0 or 4:4:4
                                ? Enums.ForeignSubsample.On : Enums.ForeignSubsample.Off,
                            optimizeCoding: true,                // Optimize Huffman tables (minimal speed cost)
                            keep: Enums.ForeignKeep.None,        // Remove metadata (smaller files)
                            interlace: false                     // No progressive JPEG (faster decode)
                        );

                        var fileInfo = new FileInfo(destinationPath);

                        _logger.LogDebug(
                            "Compressed image: {Source} -> {Destination} " +
                            "({Width}x{Height}, Quality: {Quality}, Subsampling: {Subsampling}, Output: {Size} bytes)",
                            sourcePath, destinationPath, image.Width, image.Height,
                            clampedQuality, subsampling, fileInfo.Length);

                        return true;
                    }
                    finally
                    {
                        // Dispose processed image if we created a new one (after flatten)
                        if (needsDisposal && processedImage != null)
                        {
                            processedImage.Dispose();
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("Image compression cancelled: {Source}", sourcePath);
                    throw;
                }
                catch (VipsException ex)
                {
                    _logger.LogError(ex, "NetVips error compressing image: {Source}", sourcePath);
                    return false;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to compress image: {Source}", sourcePath);
                    return false;
                }
            }, cancellationToken);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            // NetVips cleanup happens automatically
            // No explicit cleanup needed for the service itself
            _disposed = true;
        }
    }

    /// <summary>
    /// Module initializer for NetVips - ensures vips is initialized before first use
    /// </summary>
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

                // Set concurrency level - NetVips will use this many threads
                // 0 = auto-detect based on CPU cores
                NetVips.NetVips.Concurrency = 0;

                // Optionally set cache limits (in MB)
                // NetVips.NetVips.CacheSetMax(100); // Max 100MB cache
                // NetVips.NetVips.CacheSetMaxMem(50 * 1024 * 1024); // Max 50MB memory cache

                _initialized = true;
            }
        }
    }
}