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
            NetVips.Log.SetLogHandler(
                "VIPS",
                NetVips.Enums.LogLevelFlags.Warning,
                (domain, level, message) => { }
            );
            ModuleInitializer.Initialize();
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
                Directory.CreateDirectory(destinationDir);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                double distance = Math.Clamp(1.0 + (100 - quality) * 0.04, 0.1, 15.0);

                string ffArgs = $"-y -i \"{sourcePath}\" -c:v libjxl -distance {distance} -effort 7 \"{destinationPath}\"";

                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "ffmpeg",
                        Arguments = ffArgs,
                        RedirectStandardOutput = false, 
                        RedirectStandardError = true,  
                        UseShellExecute = false,
                        CreateNoWindow = true
                    },
                    EnableRaisingEvents = true
                };

                string? ffmpegError = null;
                process.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                        ffmpegError += e.Data + Environment.NewLine;
                };

                process.Start();
                process.BeginErrorReadLine();

                using (cancellationToken.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(); } catch { }
                }))
                {
                    await process.WaitForExitAsync(cancellationToken);
                }

                if (process.ExitCode != 0)
                {
                    _logger.LogError("FFmpeg error compressing lossy JPEG-XL: {Error}", ffmpegError);
                    return false;
                }

                var fileInfo = new FileInfo(destinationPath);
                _logger.LogDebug(
                    "Compressed image to lossy JPEG-XL: {Source} -> {Destination} (Distance: {Distance}, Output: {Size} bytes)",
                    sourcePath, destinationPath, distance, fileInfo.Length);

                return true;
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("Lossy JPEG-XL compression cancelled: {Source}", sourcePath);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed lossy JPEG-XL compression: {Source}", sourcePath);
                return false;
            }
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
                Directory.CreateDirectory(destinationDir);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                string ffArgs = $"-y -i \"{sourcePath}\" -c:v libjxl -distance 0.0 -effort 7 -update 1 \"{destinationPath}\"";

                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "ffmpeg",
                        Arguments = ffArgs,
                        RedirectStandardOutput = false,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    },
                    EnableRaisingEvents = true
                };

                string? ffmpegError = null;
                process.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                        ffmpegError += e.Data + Environment.NewLine;
                };

                process.Start();
                process.BeginErrorReadLine();

                using (cancellationToken.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(); } catch { }
                }))
                {
                    await process.WaitForExitAsync(cancellationToken);
                }

                if (process.ExitCode != 0)
                {
                    _logger.LogError("FFmpeg error compressing lossless JPEG-XL: {Error}", ffmpegError);
                    return false;
                }

                var fileInfo = new FileInfo(destinationPath);
                _logger.LogDebug(
                    "Compressed image to lossless JPEG-XL: {Source} -> {Destination}, Output: {Size} bytes",
                    sourcePath, destinationPath, fileInfo.Length);

                return true;
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("Lossless JPEG-XL compression cancelled: {Source}", sourcePath);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed lossless JPEG-XL compression: {Source}", sourcePath);
                return false;
            }
        }


        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
        }
    }
}