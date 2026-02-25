//using ImageDealer.Logging;
//using ImageMagick;
//using NetVips;
//using SkiaSharp;
//using System.Diagnostics;
//using System.Drawing;
//using System.Drawing.Imaging;

//#pragma warning disable CA1416

//namespace ImageDealer.Services
//{

//    public sealed class ImageCompressionServiceOLD : IImageCompressionService, IDisposable
//    {
//        private readonly ILogger<ImageCompressionServiceOLD> _logger;
//        private bool _disposed;

//        public ImageCompressionServiceOLD(ILogger<ImageCompressionServiceOLD> logger)
//        {
//            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

//            NetVips.NetVips.Concurrency = 1;
//            ModuleInitializer.Initialize();

//            NetVips.Log.SetLogHandler(
//                "VIPS",
//                NetVips.Enums.LogLevelFlags.Warning,
//                (domain, level, message) => { }
//            );
//        }

//        public async Task<bool> CompressToJpegAsync(
//            string sourcePath,
//            string destinationPath,
//            int quality,
//            double[]? transparencyBackground,
//            CancellationToken cancellationToken)
//        {
//            if (string.IsNullOrWhiteSpace(sourcePath))
//                throw new ArgumentException("Source path cannot be null or empty.", nameof(sourcePath));

//            if (string.IsNullOrWhiteSpace(destinationPath))
//                throw new ArgumentException("Destination path cannot be null or empty.", nameof(destinationPath));

//            if (!File.Exists(sourcePath))
//                throw new FileNotFoundException("Source image file not found.", sourcePath);

//            return await Task.Run(() =>
//            {
//                try
//                {
//                    cancellationToken.ThrowIfCancellationRequested();

//                    using var hybrid = TryLoadHybrid(sourcePath);

//                    using var fallbackImage = (hybrid == null) ? LoadImage(sourcePath) : null;

//                    var image = hybrid?.VipsImage ?? fallbackImage;
//                    if (image == null) return false;

//                    cancellationToken.ThrowIfCancellationRequested();

//                    bool hasAlpha = image.HasAlpha();

//                    _logger.LogDebug(
//                        "Processing image for JPEG: {Source} ({Width}x{Height}, Bands: {Bands}, HasAlpha: {HasAlpha})",
//                        sourcePath, image.Width, image.Height, image.Bands, hasAlpha);

//                    var background = hasAlpha ? (transparencyBackground ?? new double[] { 255, 255, 255 }) : null;
//                    using var flattened = hasAlpha ? image.Flatten(background: background) : null;
//                    var processedImage = flattened ?? image;

//                    cancellationToken.ThrowIfCancellationRequested();

//                    var clampedQuality = Math.Clamp(quality, 1, 100);
//                    processedImage.Jpegsave(destinationPath,
//                        q: clampedQuality,
//                        subsampleMode: Enums.ForeignSubsample.On,
//                        optimizeCoding: false,
//                        keep: Enums.ForeignKeep.None,
//                        interlace: false
//                    );

//                    var fileInfo = new FileInfo(destinationPath);

//                    _logger.LogDebug(
//                        "Compressed image to JPEG: {Source} -> {Destination} " +
//                        "({Width}x{Height}, Quality: {Quality}, Output: {Size} bytes)",
//                        sourcePath, destinationPath, image.Width, image.Height,
//                        clampedQuality, fileInfo.Length);

//                    return true;
//                }
//                catch (OperationCanceledException)
//                {
//                    _logger.LogInformation("JPEG compression cancelled: {Source}", sourcePath);
//                    throw;
//                }
//                catch (VipsException ex)
//                {
//                    _logger.LogError(ex, "NetVips error compressing image to JPEG: {Source}", sourcePath);
//                    return false;
//                }
//                catch (Exception ex)
//                {
//                    _logger.LogError(ex, "Failed to compress image to JPEG: {Source}", sourcePath);
//                    return false;
//                }
//            }, cancellationToken);
//        }

//        private static NetVips.Image? TryLoadWithVips(string sourcePath)
//        {
//            try
//            {
//                var loader = NetVips.Image.FindLoad(sourcePath);
//                if (loader == null) return null;
//                return NetVips.Image.NewFromFile(sourcePath, access: NetVips.Enums.Access.Sequential);
//            }
//            catch { return null; }
//        }

//        private static NetVips.Image? TryLoadWithSkia(string sourcePath)
//        {
//            try
//            {
//                using var skBitmap = SKBitmap.Decode(sourcePath);
//                if (skBitmap == null) return null;

//                using var converted = skBitmap.Copy(SKColorType.Rgb888x);
//                if (converted == null) return null;

//                var raw = NetVips.Image.NewFromMemory(
//                    converted.Pixels,
//                    converted.Width, converted.Height,
//                    bands: 4,
//                    format: NetVips.Enums.BandFormat.Uchar);

//                return raw.ExtractBand(0, n: 3);
//            }
//            catch { return null; }
//        }

//        private static NetVips.Image LoadWithMagick(string sourcePath)
//        {
//            using var magickImage = new MagickImage(sourcePath);
//            magickImage.ColorSpace = ColorSpace.sRGB;
//            bool hasAlpha = magickImage.HasAlpha;
//            var mapping = hasAlpha ? PixelMapping.RGBA : PixelMapping.RGB;
//            int bands = hasAlpha ? 4 : 3;
//            var pixels = magickImage.GetPixels().ToByteArray(mapping)
//                ?? throw new InvalidOperationException("Magick returned null pixel data");

//            return NetVips.Image.NewFromMemory(
//                pixels,
//                (int)magickImage.Width, (int)magickImage.Height,
//                bands: bands,
//                format: NetVips.Enums.BandFormat.Uchar);
//        }

//        private static NetVips.Image LoadImage(string sourcePath)
//        {
//            if (!sourcePath.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))
//            {
//                var vips = TryLoadWithVips(sourcePath);
//                if (vips != null) return vips;
//            }

//            return TryLoadWithSkia(sourcePath)
//                ?? LoadWithMagick(sourcePath);
//        }

//        private static HybridImageBuffer? TryLoadHybrid(string sourcePath)
//        {
//            Bitmap? bitmap = null;
//            try
//            {
//                bitmap = new Bitmap(sourcePath);
//                var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);

//                var bmpData = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);

//                ulong size = (ulong)(Math.Abs(bmpData.Stride) * bitmap.Height);

//                var vipsImage = NetVips.Image.NewFromMemory(
//                    bmpData.Scan0, size, bitmap.Width, bitmap.Height,
//                    bands: 3, format: Enums.BandFormat.Uchar);

//                if (bmpData.Stride != bitmap.Width * 3)
//                {
//                    vipsImage = vipsImage.ExtractArea(0, 0, bitmap.Width, bitmap.Height);
//                }

//                return new HybridImageBuffer(bitmap, bmpData, vipsImage);
//            }
//            catch
//            {
//                bitmap?.Dispose();
//                return null;
//            }
//        }

//        public async Task<bool> CompressToJpegXLLossyAsync(
//            string sourcePath,
//            string destinationPath,
//            double distance,
//            int effort,
//            bool modular,
//            CancellationToken cancellationToken)
//        {
//            if (string.IsNullOrWhiteSpace(sourcePath))
//                throw new ArgumentException("Source path cannot be null or empty.", nameof(sourcePath));
//            if (string.IsNullOrWhiteSpace(destinationPath))
//                throw new ArgumentException("Destination path cannot be null or empty.", nameof(destinationPath));
//            if (!File.Exists(sourcePath))
//                throw new FileNotFoundException("Source image file not found.", sourcePath);

//            if (distance < 0.0 || distance > 15.0)
//                throw new ArgumentOutOfRangeException(nameof(distance), "Distance must be between 0.0 and 15.0.");
//            if (effort < 1 || effort > 9)
//                throw new ArgumentOutOfRangeException(nameof(effort), "Effort must be between 1 and 9.");

//            var destinationDir = Path.GetDirectoryName(destinationPath);
//            if (!string.IsNullOrEmpty(destinationDir))
//                Directory.CreateDirectory(destinationDir);

//            try
//            {
//                cancellationToken.ThrowIfCancellationRequested();

//                var ffArgs =
//                    $"-y -i \"{sourcePath}\" " +
//                    $"-c:v libjxl " +
//                    $"-distance {distance} " +
//                    $"-effort {effort} " +
//                    (modular ? "-modular 1 " : "") +
//                    $"\"{destinationPath}\"";

//                using var process = StartFfmpeg(ffArgs);

//                var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
//                var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);

//                using (cancellationToken.Register(() =>
//                {
//                    try { if (!process.HasExited) process.Kill(); } catch { }
//                }))
//                {
//                    await process.WaitForExitAsync(cancellationToken);
//                }

//                var ffmpegError = await stderrTask;
//                var ffmpegOut = await stdoutTask;

//                if (process.ExitCode != 0)
//                {
//                    _logger.LogError("FFmpeg lossy JPEG-XL failed (e={Effort}): {Error}",
//                        effort, ffmpegOut);
//                    _logger.LogError("FFmpeg lossy JPEG-XL failed (e={Effort}): {Error}",
//                        effort, ffmpegError);
//                    return false;
//                }

//                _logger.LogDebug(
//                    "Lossy JXL OK: {Source} → {Dest} (d={Distance}, e={Effort}, modular={Modular}, size={Size} bytes)",
//                    sourcePath, destinationPath, distance, effort, modular,
//                    new FileInfo(destinationPath).Length);

//                return true;
//            }
//            catch (OperationCanceledException)
//            {
//                _logger.LogInformation("Lossy JPEG-XL compression cancelled: {Source}", sourcePath);
//                throw;
//            }
//            catch (Exception ex)
//            {
//                _logger.LogError(ex, "Failed lossy JPEG-XL compression: {Source}", sourcePath);
//                return false;
//            }
//        }


//        public async Task<bool> CompressToJpegXLLosslessAsync(
//            string sourcePath,
//            string destinationPath,
//            int effort,
//            CancellationToken cancellationToken)
//        {
//            if (string.IsNullOrWhiteSpace(sourcePath))
//                throw new ArgumentException("Source path cannot be null or empty.", nameof(sourcePath));
//            if (string.IsNullOrWhiteSpace(destinationPath))
//                throw new ArgumentException("Destination path cannot be null or empty.", nameof(destinationPath));
//            if (!File.Exists(sourcePath))
//                throw new FileNotFoundException("Source image file not found.", sourcePath);

//            if (effort < 1 || effort > 9)
//                throw new ArgumentOutOfRangeException(nameof(effort), "Effort must be between 1 and 9.");

//            var destinationDir = Path.GetDirectoryName(destinationPath);
//            if (!string.IsNullOrEmpty(destinationDir))
//                Directory.CreateDirectory(destinationDir);

//            try
//            {
//                cancellationToken.ThrowIfCancellationRequested();

//                var ffArgs =
//                    $"-y -i \"{sourcePath}\" " +
//                    $"-c:v libjxl " +
//                    $"-distance 0.0 " +
//                    $"-effort {effort} " +
//                    $"-modular 1 " +
//                    $"\"{destinationPath}\"";

//                using var process = StartFfmpeg(ffArgs);

//                var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
//                var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);

//                using (cancellationToken.Register(() =>
//                {
//                    try { if (!process.HasExited) process.Kill(); } catch { }
//                }))
//                {
//                    await process.WaitForExitAsync(cancellationToken);
//                }

//                var ffmpegError = await stderrTask;
//                var ffmpegOut = await stdoutTask;

//                if (process.ExitCode != 0)
//                {
//                    _logger.LogError("FFmpeg lossless JPEG-XL failed (e={Effort}): {Error}",
//                        effort, ffmpegOut);
//                    _logger.LogError("FFmpeg lossless JPEG-XL failed (e={Effort}): {Error}",
//                        effort, ffmpegError);
//                    return false;
//                }

//                _logger.LogDebug(
//                    "Lossless JXL OK: {Source} → {Dest} (e={Effort}, size={Size} bytes)",
//                    sourcePath, destinationPath, effort,
//                    new FileInfo(destinationPath).Length);

//                return true;
//            }
//            catch (OperationCanceledException)
//            {
//                _logger.LogInformation("Lossless JPEG-XL compression cancelled: {Source}", sourcePath);
//                throw;
//            }
//            catch (Exception ex)
//            {
//                _logger.LogError(ex, "Failed lossless JPEG-XL compression: {Source}", sourcePath);
//                return false;
//            }
//        }

//        private static Process StartFfmpeg(string arguments)
//        {
//            var process = new Process
//            {
//                StartInfo = new ProcessStartInfo
//                {
//                    FileName = "ffmpeg",
//                    Arguments = arguments,
//                    RedirectStandardError = true,
//                    UseShellExecute = false,
//                    CreateNoWindow = true,
//                    RedirectStandardOutput = true
//                }
//            };

//            process.Start();
//            return process;
//        }


//        public void Dispose()
//        {
//            if (_disposed)
//                return;

//            _disposed = true;
//        }
//    }
//}