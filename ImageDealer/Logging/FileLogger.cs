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
    }
}
