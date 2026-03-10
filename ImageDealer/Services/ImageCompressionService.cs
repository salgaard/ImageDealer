using NetVips;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

#pragma warning disable CA1416

namespace ImageDealer.Services
{
    /// <summary>
    /// Abstraction for compressing source images to JPEG
    /// with configurable quality and transparency handling.
    /// </summary>
    public interface IImageCompressionService
    {
        /// <summary>Compresses a source image to JPEG at the given quality, flattening transparency if present.</summary>
        Task<bool> CompressToJpegAsync(
            string sourcePath,
            string destinationPath,
            int quality,
            double[]? transparencyBackground,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Image Compression Service with System.Drawing for decoding and NetVips for encoding; produces
    /// JPEG output with configurable quality and transparency fill.
    /// </summary>
    public sealed class ImageCompressionService : IImageCompressionService, IDisposable
    {
        private readonly ILogger<ImageCompressionService> _logger;
        private bool _disposed;

        /// <summary>Creates the compression service with the given logger.</summary>
        public ImageCompressionService(ILogger<ImageCompressionService> logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            NetVips.NetVips.Concurrency = 1;

            NetVips.Log.SetLogHandler("VIPS", NetVips.Enums.LogLevelFlags.Warning, (domain, level, message) => { });
        }

        /// <summary>
        /// Compresses a source image to JPEG at the given quality, flattening transparency with the specified background if present.
        /// </summary>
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

                    // Hybrid (System.Drawing + NetVips) for BMP/PNG; Vips for formats it loads natively (e.g. JPEG)
                    using var wrapper = TryLoadHybrid(sourcePath)
                                        ?? TryLoadWithVips(sourcePath);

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

        /// <summary>
        /// Loads the image via NetVips native loader; returns null for unsupported formats.
        /// </summary>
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

        /// <summary>
        /// Loads the image via System.Drawing and wraps pixel data for NetVips; used for PNG and formats Vips cannot load.
        /// </summary>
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

        /// <summary>
        /// Interface for image wrappers that provide access to the NetVips image and dispose of resources.
        /// </summary>
        private interface IImageWrapper : IDisposable
        {
            NetVips.Image VipsImage { get; }
        }

        /// <summary>
        /// Simple wrapper for NetVips image that implements IImageWrapper and disposes of the image.
        /// </summary>
        private sealed class SimpleImageWrapper : IImageWrapper
        {
            public NetVips.Image VipsImage { get; }
            public SimpleImageWrapper(NetVips.Image img) => VipsImage = img;
            public void Dispose() => VipsImage?.Dispose();
        }

        /// <summary>
        /// Hybrid wrapper for System.Drawing bitmap and NetVips image that implements IImageWrapper and disposes of resources.
        /// </summary>
        private sealed class HybridImageWrapper : IImageWrapper
        {
            private readonly Bitmap _bitmap;
            private readonly BitmapData _data;
            public NetVips.Image VipsImage { get; }
            public HybridImageWrapper(Bitmap b, BitmapData d, NetVips.Image v) { _bitmap = b; _data = d; VipsImage = v; }
            public void Dispose() { VipsImage.Dispose(); _bitmap.UnlockBits(_data); _bitmap.Dispose(); }
        }

        /// <summary>
        /// Disposes the service; currently a no-op but required for IDisposable.
        /// </summary>
        public void Dispose()
        {
            if (!_disposed) _disposed = true;
        }
    }
}