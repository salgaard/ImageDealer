using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TurboJpegWrapper;

namespace ImageDealer.Services
{
    public interface IImageCompressionService
    {
        Task<bool> CompressImageAsync(string sourcePath, string destinationPath, int quality, CancellationToken cancellationToken);
    }

    public sealed class ImageCompressionService : IImageCompressionService, IDisposable
    {
        private readonly ILogger<ImageCompressionService> _logger;
        private readonly TJCompressor _compressor;

        public ImageCompressionService(ILogger<ImageCompressionService> logger)
        {
            _logger = logger;
            _compressor = new TJCompressor();
        }

        public async Task<bool> CompressImageAsync(string sourcePath, string destinationPath, int quality, CancellationToken cancellationToken)
        {
            return await Task.Run(() =>
            {
                try
                {
                    // Load image using System.Drawing (supports many formats)
                    using var bitmap = new Bitmap(sourcePath);
                    
                    // Ensure image is in RGB format for JPEG compression
                    Bitmap rgbBitmap = bitmap;
                    if (bitmap.PixelFormat != PixelFormat.Format24bppRgb && 
                        bitmap.PixelFormat != PixelFormat.Format32bppRgb &&
                        bitmap.PixelFormat != PixelFormat.Format32bppArgb)
                    {
                        // Convert to RGB24 format
                        rgbBitmap = new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format24bppRgb);
                        using (var graphics = Graphics.FromImage(rgbBitmap))
                        {
                            graphics.DrawImage(bitmap, 0, 0);
                        }
                    }

                    BitmapData bitmapData = default;
                    bool bitsLocked = false;
                    try
                    {
                        // Lock bits to get pixel data
                        bitmapData = rgbBitmap.LockBits(
                            new Rectangle(0, 0, rgbBitmap.Width, rgbBitmap.Height),
                            ImageLockMode.ReadOnly,
                            rgbBitmap.PixelFormat);
                        bitsLocked = true;

                        // Clamp quality to valid range (1-100)
                        var clampedQuality = Math.Clamp(quality, 1, 100);

                        // Compress using libjpeg-turbo
                        byte[] jpegData;
                        lock (_compressor) // TJCompressor is not thread-safe
                        {
                            jpegData = _compressor.Compress(
                                bitmapData.Scan0,
                                bitmapData.Stride,
                                bitmapData.Width,
                                bitmapData.Height,
                                ConvertPixelFormat(bitmapData.PixelFormat),
                                TJSubsamplingOption.Chrominance420, // Good balance of quality and file size
                                clampedQuality,
                                TJFlags.None);
                        }

                        // Write compressed JPEG to file
                        File.WriteAllBytes(destinationPath, jpegData);

                        _logger.LogDebug("Compressed image using libjpeg-turbo: {Source} -> {Destination} ({Size} bytes)",
                            sourcePath, destinationPath, jpegData.Length);
                        return true;
                    }
                    finally
                    {
                        // Unlock bits if they were locked
                        if (bitsLocked)
                        {
                            rgbBitmap.UnlockBits(bitmapData);
                        }

                        // Dispose converted bitmap if we created one
                        if (rgbBitmap != bitmap)
                        {
                            rgbBitmap.Dispose();
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to compress image: {Source}", sourcePath);
                    return false;
                }
            }, cancellationToken);
        }

        private static TJPixelFormat ConvertPixelFormat(PixelFormat pixelFormat)
        {
            return pixelFormat switch
            {
                PixelFormat.Format24bppRgb => TJPixelFormat.RGB,
                PixelFormat.Format32bppRgb => TJPixelFormat.RGBX,
                PixelFormat.Format32bppArgb => TJPixelFormat.RGBA,
                PixelFormat.Format8bppIndexed => TJPixelFormat.Gray,
                _ => TJPixelFormat.RGB // Default to RGB
            };
        }

        public void Dispose()
        {
            _compressor?.Dispose();
        }
    }
}
