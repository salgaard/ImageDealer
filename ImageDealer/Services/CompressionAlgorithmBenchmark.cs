using ImageDealer.Logging;
using NetVips;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ImageDealer.Benchmarks;

#pragma warning disable CA1416
public sealed class CompressionAlgorithmBenchmark
{
    private readonly FileLogger _logger;
    private readonly int _quality;
    private readonly double[]? _transparencyBackground;
    private readonly string _tempDir;

    // UPDATE 1: The array now returns an IImageWrapper instead of a raw NetVips.Image
    private static readonly (string Name, Func<string, IImageWrapper?> Loader)[] Algorithms =
    [
        ("Vips",                  TryLoadWithVips),
        //("Skia",                  TryLoadWithSkia),
        ("SystemDrawing-Copy",    TryLoadWithSystemDrawingOld), // Your old method
        ("SystemDrawing-Hybrid",  TryLoadHybrid),               // The Zero-Copy method
        //("Magick",                TryLoadWithMagick)
    ];

    public CompressionAlgorithmBenchmark(
        FileLogger logger,
        int quality = 85,
        double[]? transparencyBackground = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _quality = Math.Clamp(quality, 1, 100);
        _transparencyBackground = transparencyBackground;
        _tempDir = Path.Combine(Path.GetTempPath(), "img_bench_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    public async Task RunAsync(string testFilePath, CancellationToken ct = default)
    {
        _logger.LogSectionStart($"Algorithm Benchmark — {testFilePath} file × {Algorithms.Length} algorithms  Q={_quality}");

        var totals = new Dictionary<string, AlgorithmTotals>();
        foreach (var (name, _) in Algorithms)
            totals[name] = new AlgorithmTotals();

        var fileName = Path.GetFileName(testFilePath);
        var inputBytes = new FileInfo(testFilePath).Length;

        _logger.Log($"── File: {fileName,-44} | input {inputBytes / 1024.0:F1} KB", "BENCH");

        foreach (var (name, loader) in Algorithms)
        {
            if (ct.IsCancellationRequested) break;

            var result = await Task.Run(
                () => RunSingleAlgorithm(name, loader, testFilePath, fileName, inputBytes),
                ct);

            totals[name].Add(result, inputBytes);
            LogResult(fileName, name, inputBytes, result);
        }

        _logger.Log(new string('─', 90), "BENCH");
        LogSummary(totals, 1);
        _logger.LogSectionEnd("Algorithm Benchmark");

        try { Directory.Delete(_tempDir, recursive: true); }
        catch { /* best effort */ }
    }

    // UPDATE 2: RunSingleAlgorithm now uses the wrapper and disposes it at the very end
    private AlgorithmResult RunSingleAlgorithm(
        string name,
        Func<string, IImageWrapper?> loader,
        string filePath,
        string fileName,
        long inputBytes)
    {
        var result = new AlgorithmResult();
        var outputPath = Path.Combine(_tempDir, $"{name}_{Path.GetFileNameWithoutExtension(fileName)}.jpg");

        var totalSw = Stopwatch.StartNew();

        var loadSw = Stopwatch.StartNew();
        IImageWrapper? wrapper = null;
        try
        {
            wrapper = loader(filePath);
        }
        catch (Exception ex)
        {
            result.Error = $"Load threw: {ex.GetType().Name}: {ex.Message}";
            return result;
        }
        loadSw.Stop();

        if (wrapper == null)
        {
            result.Error = "Loader returned null (unsupported format or failed)";
            return result;
        }

        result.LoadMs = loadSw.ElapsedMilliseconds;

        var saveSw = Stopwatch.StartNew();
        try
        {
            // The using statement guarantees the Bitmap stays locked until saving finishes
            using (wrapper)
            {
                var image = wrapper.VipsImage;
                bool hasAlpha = image.HasAlpha();
                var background = hasAlpha
                    ? (_transparencyBackground ?? new double[] { 255, 255, 255 })
                    : null;

                using var flattened = hasAlpha ? image.Flatten(background: background) : null;
                var toSave = flattened ?? image;

                toSave.Jpegsave(outputPath,
                    q: _quality,
                    subsampleMode: NetVips.Enums.ForeignSubsample.On,
                    optimizeCoding: false,
                    keep: NetVips.Enums.ForeignKeep.None,
                    interlace: false);
            }
        }
        catch (Exception ex)
        {
            result.Error = $"Save threw: {ex.GetType().Name}: {ex.Message}";
            return result;
        }
        saveSw.Stop();
        totalSw.Stop();

        result.SaveMs = saveSw.ElapsedMilliseconds;
        result.TotalMs = totalSw.ElapsedMilliseconds;
        result.OutputBytes = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
        result.Success = true;

        return result;
    }

    // -------------------------------------------------------------------------
    // Loaders
    // -------------------------------------------------------------------------

    // UPDATE 3: The Zero-Copy Hybrid Loader
    private static IImageWrapper? TryLoadHybrid(string sourcePath)
    {
        Bitmap? bitmap = null;
        try
        {
            bitmap = new Bitmap(sourcePath);
            var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);

            // Determine format based on extension (PNGs often have Alpha, BMPs rarely do in this context)
            bool isPng = sourcePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
            var format = isPng ? PixelFormat.Format32bppPArgb : PixelFormat.Format24bppRgb;
            int bands = isPng ? 4 : 3;

            var bmpData = bitmap.LockBits(rect, ImageLockMode.ReadOnly, format);

            ulong size = (ulong)(Math.Abs(bmpData.Stride) * bitmap.Height);

            var vipsImage = NetVips.Image.NewFromMemory(
                bmpData.Scan0, size, bitmap.Width, bitmap.Height,
                bands: bands, format: NetVips.Enums.BandFormat.Uchar);

            // Handle padding if the Stride doesn't match Width * bands exactly
            if (bmpData.Stride != bitmap.Width * bands)
            {
                vipsImage = vipsImage.ExtractArea(0, 0, bitmap.Width, bitmap.Height);
            }

            return new HybridImageWrapper(bitmap, bmpData, vipsImage);
        }
        catch
        {
            bitmap?.Dispose();
            return null;
        }
    }

    private static IImageWrapper? TryLoadWithSystemDrawingOld(string sourcePath)
    {
        try
        {
            using var bitmap = new System.Drawing.Bitmap(sourcePath);
            var rect = new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height);

            var bmpData = bitmap.LockBits(
                rect,
                System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format24bppRgb);

            try
            {
                int stride = Math.Abs(bmpData.Stride);
                int totalBytes = stride * bitmap.Height;

                byte[] pixels = new byte[totalBytes];
                System.Runtime.InteropServices.Marshal.Copy(bmpData.Scan0, pixels, 0, totalBytes);

                var img = NetVips.Image.NewFromMemory(
                    pixels,
                    bitmap.Width, bitmap.Height,
                    bands: 3,
                    format: NetVips.Enums.BandFormat.Uchar);

                return new SimpleImageWrapper(img);
            }
            finally
            {
                bitmap.UnlockBits(bmpData);
            }
        }
        catch { return null; }
    }

    private static IImageWrapper? TryLoadWithVips(string sourcePath)
    {
        try
        {
            var loader = NetVips.Image.FindLoad(sourcePath);
            if (loader == null) return null;
            var img = NetVips.Image.NewFromFile(sourcePath, access: NetVips.Enums.Access.Sequential);
            return new SimpleImageWrapper(img);
        }
        catch { return null; }
    }

    //private static IImageWrapper? TryLoadWithSkia(string sourcePath)
    //{
    //    try
    //    {
    //        using var skBitmap = SKBitmap.Decode(sourcePath);
    //        if (skBitmap == null) return null;

    //        using var converted = skBitmap.Copy(SKColorType.Rgb888x);
    //        if (converted == null) return null;

    //        var raw = NetVips.Image.NewFromMemory(
    //            converted.Pixels,
    //            converted.Width, converted.Height,
    //            bands: 4,
    //            format: NetVips.Enums.BandFormat.Uchar);

    //        var finalImg = raw.ExtractBand(0, n: 3);
    //        return new SimpleImageWrapper(finalImg);
    //    }
    //    catch { return null; }
    //}

    //private static IImageWrapper? TryLoadWithMagick(string sourcePath)
    //{
    //    try
    //    {
    //        using var magickImage = new MagickImage(sourcePath);
    //        magickImage.ColorSpace = ColorSpace.sRGB;
    //        bool hasAlpha = magickImage.HasAlpha;
    //        var mapping = hasAlpha ? PixelMapping.RGBA : PixelMapping.RGB;
    //        int bands = hasAlpha ? 4 : 3;
    //        var pixels = magickImage.GetPixels().ToByteArray(mapping)
    //            ?? throw new InvalidOperationException("Magick returned null pixel data");

    //        var img = NetVips.Image.NewFromMemory(
    //            pixels,
    //            (int)magickImage.Width, (int)magickImage.Height,
    //            bands: bands,
    //            format: NetVips.Enums.BandFormat.Uchar);

    //        return new SimpleImageWrapper(img);
    //    }
    //    catch { return null; }
    //}

    // -------------------------------------------------------------------------
    // Interfaces & Wrappers
    // -------------------------------------------------------------------------

    // UPDATE 4: Lifecycle interfaces
    private interface IImageWrapper : IDisposable
    {
        NetVips.Image VipsImage { get; }
    }

    private sealed class SimpleImageWrapper : IImageWrapper
    {
        public NetVips.Image VipsImage { get; }
        public SimpleImageWrapper(NetVips.Image image) => VipsImage = image;
        public void Dispose() => VipsImage?.Dispose();
    }

    private sealed class HybridImageWrapper : IImageWrapper
    {
        private readonly Bitmap _bitmap;
        private readonly BitmapData _bmpData;
        public NetVips.Image VipsImage { get; }

        public HybridImageWrapper(Bitmap bitmap, BitmapData bmpData, NetVips.Image vipsImage)
        {
            _bitmap = bitmap;
            _bmpData = bmpData;
            VipsImage = vipsImage;
        }

        public void Dispose()
        {
            VipsImage?.Dispose();
            if (_bmpData != null) _bitmap.UnlockBits(_bmpData);
            _bitmap?.Dispose();
        }
    }

    // -------------------------------------------------------------------------
    // Result types & Loggers
    // -------------------------------------------------------------------------

    private void LogResult(string fileName, string algorithmName, long inputBytes, AlgorithmResult r)
    {
        if (!r.Success)
        {
            _logger.Log($"  {algorithmName,-20} ✗  {r.Error}", "BENCH");
            return;
        }

        double savedPct = inputBytes > 0 ? (1.0 - (double)r.OutputBytes / inputBytes) * 100.0 : 0;
        double mbPerSec = r.TotalMs > 0 ? inputBytes / 1_048_576.0 / (r.TotalMs / 1000.0) : 0;

        _logger.Log(
            string.Format(
                "  {0,-20} ✓  load={1,5}ms  save={2,5}ms  total={3,5}ms  out={4,7:F1}KB  saved={5,5:F1}%  {6,6:F2}MB/s",
                algorithmName, r.LoadMs, r.SaveMs, r.TotalMs, r.OutputBytes / 1024.0, savedPct, mbPerSec),
            "BENCH");
    }

    private void LogSummary(Dictionary<string, AlgorithmTotals> totals, int fileCount)
    {
        _logger.Log(new string('═', 100), "BENCH");
        _logger.Log($"{"SUMMARY",-20}  {"Succeeded",-10}  {"Avg Load",-10}  {"Avg Save",-10}  {"Avg Total",-10}  {"Avg MB/s",-10}", "BENCH");
        _logger.Log(new string('─', 100), "BENCH");

        foreach (var (name, _) in Algorithms)
        {
            var t = totals[name];
            if (t.SuccessCount == 0)
            {
                _logger.Log($"  {name,-20}  0 / {fileCount} — all failed or unsupported", "BENCH");
                continue;
            }

            _logger.Log(
                string.Format(
                    "  {0,-20}  {1,2}/{2,-6}    {3,6}ms    {4,6}ms    {5,6}ms    {6,6:F2} MB/s",
                    name, t.SuccessCount, fileCount,
                    t.SuccessCount > 0 ? t.TotalLoadMs / t.SuccessCount : 0,
                    t.SuccessCount > 0 ? t.TotalSaveMs / t.SuccessCount : 0,
                    t.SuccessCount > 0 ? t.TotalMs / t.SuccessCount : 0,
                    t.AvgMbPerSec),
                "BENCH");
        }
        _logger.Log(new string('═', 100), "BENCH");
    }

    private sealed class AlgorithmResult
    {
        public bool Success { get; set; }
        public long LoadMs { get; set; }
        public long SaveMs { get; set; }
        public long TotalMs { get; set; }
        public long OutputBytes { get; set; }
        public string? Error { get; set; }
    }

    private sealed class AlgorithmTotals
    {
        public int SuccessCount { get; private set; }
        public long TotalLoadMs { get; private set; }
        public long TotalSaveMs { get; private set; }
        public long TotalMs { get; private set; }
        private long _totalInputBytes;
        private long _totalElapsedMs;

        public double AvgMbPerSec => _totalElapsedMs > 0
            ? _totalInputBytes / 1_048_576.0 / (_totalElapsedMs / 1000.0)
            : 0;

        public void Add(AlgorithmResult r, long inputBytes)
        {
            if (!r.Success) return;
            SuccessCount++;
            TotalLoadMs += r.LoadMs;
            TotalSaveMs += r.SaveMs;
            TotalMs += r.TotalMs;
            _totalInputBytes += inputBytes;
            _totalElapsedMs += r.TotalMs;
        }
    }
}