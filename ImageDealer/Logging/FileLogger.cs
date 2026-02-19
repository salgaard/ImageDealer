using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;

namespace ImageDealer.Logging
{
    public sealed class FileLogger : IDisposable
    {
        private readonly string _path;
        private readonly BlockingCollection<string> _logQueue = new(new ConcurrentQueue<string>());
        private readonly Task _writeTask;
        private bool _disposed;

        public FileLogger(string path)
        {
            _path = path ?? throw new ArgumentNullException(nameof(path));

            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            _writeTask = Task.Run(ProcessQueue);
        }

        public void Log(string message, string tag = "PERF")
        {
            if (_disposed) return;

            try
            {
                var line = $"{DateTime.UtcNow:O} [{tag}] {message}";
                _logQueue.Add(line);
            }
            catch (InvalidOperationException) { }
        }

        private void ProcessQueue()
        {
            try
            {
                using var writer = new StreamWriter(_path, append: true) { AutoFlush = true };
                foreach (var line in _logQueue.GetConsumingEnumerable())
                {
                    writer.WriteLine(line);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Critical Logger Error: {ex}");
            }
        }

        public void LogSectionStart(string sectionName)
        {
            Log($"----- START {sectionName} -----", "SECTION");
        }

        public void LogSectionEnd(string sectionName)
        {
            Log($"----- END {sectionName} -----", "SECTION");
        }

        public void LogCompressionResult(
            string fileName,
            string format,
            double? distance,
            int? effort,
            bool? modular,
            long originalSize,
            long compressedSize,
            long compressionTimeMs)
        {
            var line = string.Format(
                "{0,-20} | {1,-18} | d={2,5} | e={3,2} | m={4,-5} | Original: {5,8:F1} KB | Compressed: {6,8:F1} KB | Time: {7,5} ms",
                fileName,
                format,
                distance ?? 0.0,
                effort ?? 0,
                modular ?? false,
                originalSize / 1024.0,
                compressedSize / 1024.0,
                compressionTimeMs);

            Log(line, "COMPRESS");
        }

        public void LogCompressionSummary(
            string format,
            int fileCount,
            double avgRatioPercent,
            double avgTimeMs,
            double totalSavedMB)
        {
            var line = string.Format(
                "{0,-25} | Files: {1,3} | Avg Ratio: {2,6:F2}% | Avg Time: {3,6:F0} ms | Saved: {4,8:F2} MB",
                format,
                fileCount,
                avgRatioPercent,
                avgTimeMs,
                totalSavedMB);

            Log(line, "C-SUMMARY");
        }

        public void LogUploadResult(string fileName, long size, long timeMs, int retries)
        {
            var line = string.Format(
                "{0,-20} | UPLOAD             | Size: {1,8:F1} KB | Time: {2,6} ms | Retries: {3,1}",
                fileName,
                size / 1024.0,
                timeMs,
                retries);

            Log(line, "UPLOAD");
        }

        public void LogUploadSummary(int fileCount, double totalMB, double avgTimeMs, int totalRetries)
        {
            var line = string.Format(
                "UPLOAD SUMMARY            | Files: {0,3} | Total: {1,8:F2} MB | Avg Time: {2,6:F0} ms | Total Retries: {3,2}",
                fileCount,
                totalMB,
                avgTimeMs,
                totalRetries);

            Log(line, "U-SUMMARY");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _logQueue.CompleteAdding();
            try
            {
                _writeTask.Wait(TimeSpan.FromSeconds(5));
            }
            catch { }
            finally
            {
                _logQueue.Dispose();
            }
        }
    }
}