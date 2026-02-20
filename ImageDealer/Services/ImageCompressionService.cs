using ImageDealer.Logging;
using NetVips;
using System.Diagnostics;
using System.Drawing;
using ImageMagick;
using SkiaSharp;

#pragma warning disable CA1416

namespace ImageDealer.Services
{
    public interface IImageCompressionService
    {
        Task<bool> CompressToJpegAsync(
            string sourcePath,
            string destinationPath,
            int quality,
            double[]? transparencyBackground,
            CancellationToken cancellationToken);

        Task<bool> CompressToJpegXLLossyAsync(
            string sourcePath,
            string destinationPath,
            double distance,
            int effort,
            bool modular,
            CancellationToken cancellationToken);

        Task<bool> CompressToJpegXLLosslessAsync(
            string sourcePath,
            string destinationPath,
            int effort,
            CancellationToken cancellationToken);
    }

    public sealed class ImageCompressionService : IImageCompressionService, IDisposable
    {
        private readonly ILogger<ImageCompressionService> _logger;
        private bool _disposed;

        public ImageCompressionService(ILogger<ImageCompressionService> logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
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

                    using var image = LoadImage(sourcePath);

                    cancellationToken.ThrowIfCancellationRequested();

                    NetVips.Image processedImage = image;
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

        private static NetVips.Image LoadImage(string sourcePath)
        {
            var loader = NetVips.Image.FindLoad(sourcePath);
            if (loader != null)
            {
                return NetVips.Image.NewFromFile(sourcePath, access: Enums.Access.Sequential);
            }

            // Fallback 1: SkiaSharp
            using var skBitmap = SKBitmap.Decode(sourcePath);
            if (skBitmap != null)
            {
                using var rgb = skBitmap.Copy(SKColorType.Rgb888x);
                return NetVips.Image.NewFromMemory(
                    rgb.Bytes,
                    rgb.Width,
                    rgb.Height,
                    bands: 3,
                    format: Enums.BandFormat.Uchar);
            }

            // Fallback 2: System.Drawing
            try
            {
                using var bitmap = new System.Drawing.Bitmap(sourcePath);
                using var converted = new System.Drawing.Bitmap(
                    bitmap.Width, bitmap.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                using (var g = System.Drawing.Graphics.FromImage(converted))
                    g.DrawImage(bitmap, 0, 0);

                var rect = new System.Drawing.Rectangle(0, 0, converted.Width, converted.Height);
                var bmpData = converted.LockBits(rect,
                    System.Drawing.Imaging.ImageLockMode.ReadOnly,
                    System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                try
                {
                    int stride = Math.Abs(bmpData.Stride);
                    byte[] pixels = new byte[stride * converted.Height];
                    System.Runtime.InteropServices.Marshal.Copy(bmpData.Scan0, pixels, 0, pixels.Length);
                    return NetVips.Image.NewFromMemory(
                        pixels,
                        converted.Width,
                        converted.Height,
                        bands: 3,
                        format: Enums.BandFormat.Uchar);
                }
                finally
                {
                    converted.UnlockBits(bmpData);
                }
            }
            catch (Exception)
            {
                // System.Drawing couldn't handle it, fall through to Magick.NET
            }

            // Fallback 3: Magick.NET (last resort)
            using var magickImage = new MagickImage(sourcePath);
            magickImage.ColorSpace = ColorSpace.sRGB;
            var pixelCollection = magickImage.GetPixels();
            var pixels2 = pixelCollection.ToByteArray(PixelMapping.RGB)
                ?? throw new InvalidOperationException($"Unable to load image from: {sourcePath}");

            return NetVips.Image.NewFromMemory(
                pixels2,
                (int)magickImage.Width,
                (int)magickImage.Height,
                bands: 3,
                format: Enums.BandFormat.Uchar);
        }

        public async Task<bool> CompressToJpegXLLossyAsync(
            string sourcePath,
            string destinationPath,
            double distance,
            int effort,
            bool modular,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
                throw new ArgumentException("Source path cannot be null or empty.", nameof(sourcePath));
            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("Destination path cannot be null or empty.", nameof(destinationPath));
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("Source image file not found.", sourcePath);

            if (distance < 0.0 || distance > 15.0)
                throw new ArgumentOutOfRangeException(nameof(distance), "Distance must be between 0.0 and 15.0.");
            if (effort < 1 || effort > 9)
                throw new ArgumentOutOfRangeException(nameof(effort), "Effort must be between 1 and 9.");

            var destinationDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destinationDir))
                Directory.CreateDirectory(destinationDir);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var ffArgs =
                    $"-y -i \"{sourcePath}\" " +
                    $"-c:v libjxl " +
                    $"-distance {distance} " +
                    $"-effort {effort} " +
                    (modular ? "-modular 1 " : "") +
                    $"\"{destinationPath}\"";

                using var process = StartFfmpeg(ffArgs);

                var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
                var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);

                using (cancellationToken.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(); } catch { }
                }))
                {
                    await process.WaitForExitAsync(cancellationToken);
                }

                var ffmpegError = await stderrTask;
                var ffmpegOut = await stdoutTask;

                if (process.ExitCode != 0)
                {
                    _logger.LogError("FFmpeg lossy JPEG-XL failed (e={Effort}): {Error}",
                        effort, ffmpegOut);
                    _logger.LogError("FFmpeg lossy JPEG-XL failed (e={Effort}): {Error}",
                        effort, ffmpegError);
                    return false;
                }

                _logger.LogDebug(
                    "Lossy JXL OK: {Source} → {Dest} (d={Distance}, e={Effort}, modular={Modular}, size={Size} bytes)",
                    sourcePath, destinationPath, distance, effort, modular,
                    new FileInfo(destinationPath).Length);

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
            int effort,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
                throw new ArgumentException("Source path cannot be null or empty.", nameof(sourcePath));
            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("Destination path cannot be null or empty.", nameof(destinationPath));
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("Source image file not found.", sourcePath);

            if (effort < 1 || effort > 9)
                throw new ArgumentOutOfRangeException(nameof(effort), "Effort must be between 1 and 9.");

            var destinationDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destinationDir))
                Directory.CreateDirectory(destinationDir);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var ffArgs =
                    $"-y -i \"{sourcePath}\" " +
                    $"-c:v libjxl " +
                    $"-distance 0.0 " +
                    $"-effort {effort} " +
                    $"-modular 1 " +
                    $"\"{destinationPath}\"";

                using var process = StartFfmpeg(ffArgs);

                var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
                var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);

                using (cancellationToken.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(); } catch { }
                }))
                {
                    await process.WaitForExitAsync(cancellationToken);
                }

                var ffmpegError = await stderrTask;
                var ffmpegOut = await stdoutTask;

                if (process.ExitCode != 0)
                {
                    _logger.LogError("FFmpeg lossless JPEG-XL failed (e={Effort}): {Error}",
                        effort, ffmpegOut);
                    _logger.LogError("FFmpeg lossless JPEG-XL failed (e={Effort}): {Error}",
                        effort, ffmpegError);
                    return false;
                }

                _logger.LogDebug(
                    "Lossless JXL OK: {Source} → {Dest} (e={Effort}, size={Size} bytes)",
                    sourcePath, destinationPath, effort,
                    new FileInfo(destinationPath).Length);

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

        private static Process StartFfmpeg(string arguments)
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = arguments,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true
                }
            };

            process.Start();
            return process;
        }



        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
        }
    }
}