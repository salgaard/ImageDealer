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

            NetVips.NetVips.Concurrency = 1;
            ModuleInitializer.Initialize();

            NetVips.Log.SetLogHandler(
                "VIPS",
                NetVips.Enums.LogLevelFlags.Warning,
                (domain, level, message) => { }
            );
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

            return await Task.Run(() =>
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var clampedQuality = Math.Clamp(quality, 1, 100);

                    using var image = LoadImage(sourcePath);

                    cancellationToken.ThrowIfCancellationRequested();

                    bool hasAlpha = image.HasAlpha();

                    _logger.LogDebug(
                        "Processing image for JPEG: {Source} ({Width}x{Height}, Bands: {Bands}, HasAlpha: {HasAlpha})",
                        sourcePath, image.Width, image.Height, image.Bands, hasAlpha);

                    var background = hasAlpha ? (transparencyBackground ?? new double[] { 255, 255, 255 }) : null;
                    using var flattened = hasAlpha ? image.Flatten(background: background) : null;
                    var processedImage = flattened ?? image;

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

        private static NetVips.Image? TryLoadWithVips(string sourcePath)
        {
            try
            {
                var loader = NetVips.Image.FindLoad(sourcePath);
                if (loader == null) return null;
                return NetVips.Image.NewFromFile(sourcePath, access: Enums.Access.Sequential);
            }
            catch
            {
                return null;
            }
        }

        private static NetVips.Image? TryLoadWithSkia(string sourcePath)
        {
            try
            {
                using var skBitmap = SKBitmap.Decode(sourcePath);
                if (skBitmap == null) return null;

                using var ms = new MemoryStream();
                if (!skBitmap.Encode(ms, SKEncodedImageFormat.Png, 100))
                    return null;

                return NetVips.Image.NewFromBuffer(ms.ToArray());
            }
            catch
            {
                return null;
            }
        }

        private static NetVips.Image? TryLoadWithSystemDrawing(string sourcePath)
        {
            try
            {
                using var bitmap = new System.Drawing.Bitmap(sourcePath);
                using var converted = new System.Drawing.Bitmap(
                    bitmap.Width, bitmap.Height,
                    System.Drawing.Imaging.PixelFormat.Format24bppRgb);

                using (var g = System.Drawing.Graphics.FromImage(converted))
                    g.DrawImage(bitmap, 0, 0);

                var rect = new System.Drawing.Rectangle(0, 0, converted.Width, converted.Height);
                var bmpData = converted.LockBits(
                    rect,
                    System.Drawing.Imaging.ImageLockMode.ReadOnly,
                    System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                try
                {
                    int stride = Math.Abs(bmpData.Stride);
                    int rowBytes = converted.Width * 3;
                    byte[] pixels = new byte[rowBytes * converted.Height];

                    for (int y = 0; y < converted.Height; y++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(
                            IntPtr.Add(bmpData.Scan0, y * stride),
                            pixels,
                            y * rowBytes,
                            rowBytes);
                    }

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
            catch
            {
                return null;
            }
        }

        private static NetVips.Image LoadWithMagick(string sourcePath)
        {
            using var magickImage = new MagickImage(sourcePath);
            magickImage.ColorSpace = ColorSpace.sRGB;

            // Use RGBA so NetVips sees the alpha channel and Flatten() can composite
            // it correctly onto a background. A 3-band image would cause HasAlpha()
            // to return false and silently discard transparency as undefined pixels.
            bool hasAlpha = magickImage.HasAlpha;
            var mapping = hasAlpha ? PixelMapping.RGBA : PixelMapping.RGB;
            int bands = hasAlpha ? 4 : 3;

            var pixels = magickImage.GetPixels().ToByteArray(mapping)
                ?? throw new InvalidOperationException(
                       $"Magick.NET returned null pixel data for: {sourcePath}");

            return NetVips.Image.NewFromMemory(
                pixels,
                (int)magickImage.Width,
                (int)magickImage.Height,
                bands: bands,
                format: Enums.BandFormat.Uchar);
        }

        private static NetVips.Image LoadImage(string sourcePath) =>
            TryLoadWithVips(sourcePath) ??
            TryLoadWithSkia(sourcePath) ??
            TryLoadWithSystemDrawing(sourcePath) ??
            LoadWithMagick(sourcePath);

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