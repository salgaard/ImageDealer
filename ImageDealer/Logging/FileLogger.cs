using System;
using System.IO;

namespace ImageDealer.Logging
{
    public sealed class FileLogger
    {
        private readonly string _path;
        private readonly object _lock = new();

        public FileLogger(string path)
        {
            _path = path ?? throw new ArgumentNullException(nameof(path));
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
        }

        public void Log(string message)
        {
            var line = $"{DateTime.UtcNow:O} {message}";
            lock (_lock)
            {
                File.AppendAllText(_path, line + Environment.NewLine);
            }
        }

        public void LogError(string message, Exception ex)
        {
            Log($"{message} | ERROR: {ex}");
        }

        public void LogSectionStart(string sectionName)
        {
            Log($"----- START {sectionName} at {DateTime.UtcNow:O} -----");
        }

        public void LogSectionEnd(string sectionName)
        {
            Log($"----- END {sectionName} at {DateTime.UtcNow:O} -----");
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

            Log(line);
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

            Log(line);
        }
    }
}
