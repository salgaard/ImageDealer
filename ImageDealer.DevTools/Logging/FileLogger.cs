using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ImageDealer.DevTools.Logging;

/// <summary>
/// Asynchronous file logger that queues log lines and writes them on a background
/// thread with date-rotated files and optional size caps for performance/metrics logs.
/// </summary>
public sealed class FileLogger : IDisposable
{
    private const int QueueCapacity = 2_000;
    private const int FlushEveryLines = 25;
    private const int FlushEveryMs = 2_000;
    private const long MaxFileSizeBytes = 50L * 1024 * 1024;

    private readonly string _baseLogPath;
    private readonly BlockingCollection<string>? _queue;
    private readonly Task? _writeTask;
    private volatile bool _disposed;
    private long _droppedCount;

    public bool Enabled { get; }

    /// <summary>Creates the file logger with the given path and optional enable flag.</summary>
    public FileLogger(string path, bool enabled = true)
    {
        _baseLogPath = path ?? throw new ArgumentNullException(nameof(path));
        Enabled = enabled;

        if (!enabled)
            return;

        EnsureDirectory(path);

        _queue = new BlockingCollection<string>(new ConcurrentQueue<string>(), QueueCapacity);
        _writeTask = Task.Factory.StartNew(
            ProcessQueue,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    /// <summary>Queues a log line with the given tag for async write.</summary>
    public void Log(string message, string tag = "PERF")
    {
        if (!Enabled || _disposed) return;

        var line = $"{DateTime.UtcNow:O} [{tag,-9}] {message}";

        if (!_queue!.TryAdd(line))
            Interlocked.Increment(ref _droppedCount);
    }

    /// <summary>Logs the start of a named section.</summary>
    public void LogSectionStart(string sectionName) =>
        Log($"━━━ START {sectionName} ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━", "SECTION");

    /// <summary>Logs the end of a named section.</summary>
    public void LogSectionEnd(string sectionName) =>
        Log($"━━━ END   {sectionName} ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━", "SECTION");

    /// <summary>Logs a single compression result (file, sizes, elapsed ms).</summary>
    public void LogCompressionResult(
        string fileName,
        long originalBytes,
        long compressedBytes,
        long elapsedMs)
    {
        double savedPct = originalBytes > 0
            ? (1.0 - (double)compressedBytes / originalBytes) * 100.0
            : 0.0;

        var line = string.Format(
            "{0,-40} | {1,8:F1} KB → {2,8:F1} KB | saved {3,5:F1}% | {4,5} ms",
            TruncateFileName(fileName, 40),
            originalBytes / 1024.0,
            compressedBytes / 1024.0,
            savedPct,
            elapsedMs);

        Log(line, "COMPRESS");
    }

    /// <summary>Logs a batch compression summary (file count, totals, throughput).</summary>
    public void LogCompressionBatchSummary(
        int fileCount,
        long totalOriginalBytes,
        long totalCompressedBytes,
        long elapsedMs,
        int failedCount = 0,
        int skippedCount = 0)
    {
        double savedPct = totalOriginalBytes > 0
            ? (1.0 - (double)totalCompressedBytes / totalOriginalBytes) * 100.0
            : 0.0;

        double throughput = elapsedMs > 0
            ? fileCount / (elapsedMs / 1000.0)
            : 0;

        var line = string.Format(
            "Files={0,3} ok  {1,2} fail  {2,2} skip | " +
            "{3,8:F2} MB → {4,8:F2} MB | saved {5,5:F1}% | " +
            "{6,5} ms  ({7,5:F1} files/s)",
            fileCount,
            failedCount,
            skippedCount,
            totalOriginalBytes / 1_048_576.0,
            totalCompressedBytes / 1_048_576.0,
            savedPct,
            elapsedMs,
            throughput);

        Log(line, "C-BATCH");
    }

    /// <summary>Logs a single upload result (file, bytes, elapsed ms, retries).</summary>
    public void LogUploadResult(
        string fileName,
        long bytes,
        long elapsedMs,
        int retries)
    {
        double speedMbps = elapsedMs > 0
            ? bytes / 1_048_576.0 / (elapsedMs / 1000.0)
            : 0;

        var line = string.Format(
            "{0,-40} | {1,8:F1} KB | {2,5} ms | {3,5:F2} MB/s | retries={4}",
            TruncateFileName(fileName, 40),
            bytes / 1024.0,
            elapsedMs,
            speedMbps,
            retries);

        Log(line, "UPLOAD");
    }

    public void LogUploadBatchSummary(
        int fileCount,
        long totalBytes,
        long elapsedMs,
        int failedCount = 0,
        int totalRetries = 0)
    {
        double avgSpeedMbps = elapsedMs > 0
            ? totalBytes / 1_048_576.0 / (elapsedMs / 1000.0)
            : 0;

        double throughput = elapsedMs > 0
            ? fileCount / (elapsedMs / 1000.0)
            : 0;

        var line = string.Format(
            "Files={0,3} ok  {1,2} fail | " +
            "{2,8:F2} MB total | {3,5} ms | " +
            "avg {4,5:F2} MB/s | {5,5:F1} files/s | retries={6}",
            fileCount,
            failedCount,
            totalBytes / 1_048_576.0,
            elapsedMs,
            avgSpeedMbps,
            throughput,
            totalRetries);

        Log(line, "U-BATCH");
    }

    private void ProcessQueue()
    {
        try
        {
            var currentPath = BuildRotatedPath();
            var writer = OpenWriter(currentPath);
            var lastFlushTime = Environment.TickCount64;
            int pendingLines = 0;
            var today = DateTime.UtcNow.Date;

            try
            {
                foreach (var line in _queue!.GetConsumingEnumerable())
                {
                    var now = DateTime.UtcNow;
                    if (now.Date != today || new FileInfo(currentPath).Length >= MaxFileSizeBytes)
                    {
                        writer.Flush();
                        writer.Dispose();
                        today = now.Date;
                        currentPath = BuildRotatedPath(now);
                        writer = OpenWriter(currentPath);
                        pendingLines = 0;
                    }

                    writer.WriteLine(line);
                    pendingLines++;

                    var ticksNow = Environment.TickCount64;
                    if (pendingLines >= FlushEveryLines || ticksNow - lastFlushTime >= FlushEveryMs)
                    {
                        writer.Flush();
                        pendingLines = 0;
                        lastFlushTime = ticksNow;
                    }
                }

                writer.Flush();

                long dropped = Interlocked.Read(ref _droppedCount);
                if (dropped > 0)
                    writer.WriteLine($"{DateTime.UtcNow:O} [WARNING  ] {dropped} log messages were dropped due to queue saturation");

                writer.Flush();
            }
            finally
            {
                writer.Dispose();
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[FileLogger FATAL] {ex}");
        }
    }

    private string BuildRotatedPath(DateTime? dt = null)
    {
        var date = (dt ?? DateTime.UtcNow).ToString("yyyy-MM-dd");
        var dir = Path.GetDirectoryName(_baseLogPath) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(_baseLogPath);
        var ext = Path.GetExtension(_baseLogPath);
        return Path.Combine(dir, $"{stem}_{date}{ext}");
    }

    private static StreamWriter OpenWriter(string path)
    {
        EnsureDirectory(path);
        return new StreamWriter(path, append: true) { AutoFlush = false };
    }

    private static void EnsureDirectory(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    private static string TruncateFileName(string name, int max) =>
        name.Length <= max ? name : "…" + name[^(max - 1)..];

    /// <summary>Stops the write task and disposes resources.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (!Enabled) return;

        _queue!.CompleteAdding();

        try { _writeTask!.Wait(TimeSpan.FromSeconds(5)); }
        catch { } // Wait for flush; ignore timeout on dispose
        finally { _queue.Dispose(); }
    }
}
