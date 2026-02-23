using ImageDealer.Logging;
using NetVips;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

#pragma warning disable CA1416 // Validate platform compatibility

namespace ImageDealer.Services
{
    public sealed class ImageCompressionServiceNEW : IImageCompressionService, IDisposable
    {
        private readonly ILogger<ImageCompressionServiceNEW> _logger;
        private bool _disposed;

        public ImageCompressionServiceNEW(ILogger<ImageCompressionServiceNEW> logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            NetVips.NetVips.Concurrency = 1;

            NetVips.Log.SetLogHandler("VIPS", NetVips.Enums.LogLevelFlags.Warning, (domain, level, message) => { });
        }

        public async Task<bool> CompressToJpegAsync(
            string sourcePath,
            string destinationPath,
            int quality,
            double[]? transparencyBackground,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
                throw new ArgumentException("Source path required.", nameof(sourcePath));
            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("Destination path required.", nameof(destinationPath));

            return await Task.Run(() =>
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    using var wrapper = TryLoadWithVips(sourcePath)
                                        ?? TryLoadHybrid(sourcePath);

                    if (wrapper == null)
                    {
                        _logger.LogError("All loaders failed for: {Source}", sourcePath);
                        return false;
                    }

                    var image = wrapper.VipsImage;
                    bool hasAlpha = image.HasAlpha();

                    var background = hasAlpha
                        ? (transparencyBackground ?? new double[] { 255, 255, 255 })
                        : null;

                    using var flattened = hasAlpha ? image.Flatten(background: background) : null;
                    var processedImage = flattened ?? image;

                    cancellationToken.ThrowIfCancellationRequested();

                    processedImage.Jpegsave(
                        destinationPath,
                        q: Math.Clamp(quality, 1, 100),
                        subsampleMode: Enums.ForeignSubsample.On,
                        optimizeCoding: false,
                        keep: Enums.ForeignKeep.None,
                        interlace: false
                    );

                    return true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "JPEG compression failed for {Source}", sourcePath);
                    return false;
                }
            }, cancellationToken);
        }

        private static IImageWrapper? TryLoadWithVips(string sourcePath)
        {
            try
            {
                var loader = NetVips.Image.FindLoad(sourcePath);
                if (loader == null) return null;

                if (loader.Contains("magickload") ||
                    sourcePath.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))
                    return null;

                var img = NetVips.Image.NewFromFile(
                    sourcePath,
                    access: Enums.Access.Sequential,
                    failOn: Enums.FailOn.None);

                return new SimpleImageWrapper(img);
            }
            catch { return null; }
        }

        private static IImageWrapper? TryLoadHybrid(string sourcePath)
        {
            Bitmap? bitmap = null;
            try
            {
                bitmap = new Bitmap(sourcePath);

                bool isPng = sourcePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase);

                var format = isPng ? PixelFormat.Format32bppArgb : PixelFormat.Format24bppRgb;
                int bands = isPng ? 4 : 3;

                var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
                var bmpData = bitmap.LockBits(rect, ImageLockMode.ReadOnly, format);

                ulong size = (ulong)(Math.Abs(bmpData.Stride) * bitmap.Height);

                var vipsImage = NetVips.Image.NewFromMemory(
                    bmpData.Scan0, size,
                    bitmap.Width, bitmap.Height,
                    bands: bands,
                    format: Enums.BandFormat.Uchar);

                if (bmpData.Stride != bitmap.Width * bands)
                    vipsImage = vipsImage.ExtractArea(0, 0, bitmap.Width, bitmap.Height);

                return new HybridImageWrapper(bitmap, bmpData, vipsImage);
            }
            catch
            {
                bitmap?.Dispose();
                return null;
            }
        }

        #region FFmpeg JPEG-XL Logic

        public async Task<bool> CompressToJpegXLLossyAsync(
            string sourcePath, string destinationPath,
            double distance, int effort, bool modular,
            CancellationToken cancellationToken)
        {
            var ffArgs = $"-y -i \"{sourcePath}\" -c:v libjxl -distance {distance} -effort {effort} " +
                         $"{(modular ? "-modular 1 " : "")}\"{destinationPath}\"";
            return await RunFfmpegAsync(ffArgs, cancellationToken);
        }

        public async Task<bool> CompressToJpegXLLosslessAsync(
            string sourcePath, string destinationPath,
            int effort,
            CancellationToken cancellationToken)
        {
            var ffArgs = $"-y -i \"{sourcePath}\" -c:v libjxl -distance 0.0 -effort {effort} -modular 1 \"{destinationPath}\"";
            return await RunFfmpegAsync(ffArgs, cancellationToken);
        }

        private async Task<bool> RunFfmpegAsync(string args, CancellationToken ct)
        {
            try
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "ffmpeg",
                        Arguments = args,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };
                process.Start();
                await process.WaitForExitAsync(ct);
                return process.ExitCode == 0;
            }
            catch { return false; }
        }

        #endregion

        #region Lifecycle Wrappers

        private interface IImageWrapper : IDisposable
        {
            NetVips.Image VipsImage { get; }
        }

        private sealed class SimpleImageWrapper : IImageWrapper
        {
            public NetVips.Image VipsImage { get; }
            public SimpleImageWrapper(NetVips.Image img) => VipsImage = img;
            public void Dispose() => VipsImage?.Dispose();
        }

        private sealed class HybridImageWrapper : IImageWrapper
        {
            private readonly Bitmap _bitmap;
            private readonly BitmapData _data;
            public NetVips.Image VipsImage { get; }
            public HybridImageWrapper(Bitmap b, BitmapData d, NetVips.Image v) { _bitmap = b; _data = d; VipsImage = v; }
            public void Dispose() { VipsImage.Dispose(); _bitmap.UnlockBits(_data); _bitmap.Dispose(); }
        }

        #endregion

        public void Dispose()
        {
            if (!_disposed) _disposed = true;
        }
    }
}