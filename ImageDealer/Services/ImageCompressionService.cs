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
        None,
        Standard
    }

    public sealed class ImageCompressionService : IImageCompressionService, IDisposable
    {
        private readonly ILogger<ImageCompressionService> _logger;
        private bool _disposed;

        public ImageCompressionService(ILogger<ImageCompressionService> logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            ModuleInitializer.VipsInitialize();
        }

        public Task<bool> CompressImageAsync(string sourcePath, string destinationPath, int quality, CancellationToken cancellationToken)
        {
            return CompressImageAsync(sourcePath, destinationPath, quality, JpegSubsample.None, cancellationToken);
        }

        public Task<bool> CompressImageAsync(
            string sourcePath,
            string destinationPath,
            int quality,
            JpegSubsample subsampling,
            CancellationToken cancellationToken)
        {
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
                            "Processing image: {Source} ({Width}x{Height}, Bands: {Bands}, HasAlpha: {HasAlpha})",
                            sourcePath, image.Width, image.Height, image.Bands, hasAlpha);

                        if (hasAlpha)
                        {
                            processedImage = image.Flatten(background: transparencyBackground);
                            needsDisposal = true;

                            _logger.LogDebug("Flattened alpha channel onto RGB({R}, {G}, {B}) background",
                                transparencyBackground[0], transparencyBackground[1], transparencyBackground[2]);
                        }

                        cancellationToken.ThrowIfCancellationRequested();

                        bool subsampleOn = subsampling == JpegSubsample.Standard;

                        processedImage.Jpegsave(destinationPath,

                            q: clampedQuality,
                            subsampleMode: subsampleOn
                                ? Enums.ForeignSubsample.On : Enums.ForeignSubsample.Off,
                            optimizeCoding: true,
                            keep: Enums.ForeignKeep.None,
                            interlace: false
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