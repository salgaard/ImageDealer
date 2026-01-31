using System;
using System.IO;
using Microsoft.Extensions.Logging;

namespace ImageDealerUI.Logging
{
    internal sealed class FileLoggerProvider : ILoggerProvider
    {
        private readonly string _path;
        private readonly object _lock = new();
        private readonly LogLevel _minLevel;

        public FileLoggerProvider(string path, LogLevel minLevel = LogLevel.Information)
        {
            _path = path ?? throw new ArgumentNullException(nameof(path));
            _minLevel = minLevel;

            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
            }
            catch
            {
            }
        }

        public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

        internal void WriteLog(string message)
        {
            try
            {
                lock (_lock)
                {
                    File.AppendAllText(_path, message + Environment.NewLine);
                }
            }
            catch
            {
            }
        }

        internal bool IsEnabled(LogLevel level) => level >= _minLevel;

        public void Dispose() { }

        private sealed class FileLogger : ILogger
        {
            private readonly FileLoggerProvider _provider;
            private readonly string _category;

            public FileLogger(FileLoggerProvider provider, string category)
            {
                _provider = provider;
                _category = category;
            }

            public IDisposable BeginScope<TState>(TState state) => NullScope.Instance;

            public bool IsEnabled(LogLevel logLevel) => _provider.IsEnabled(logLevel);

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                var msg = formatter(state, exception);
                var line = $"{DateTime.UtcNow:O} [{logLevel}] {_category}: {msg}";
                if (exception != null)
                {
                    line += "\n" + exception;
                }
                _provider.WriteLog(line);
            }
        }

        private sealed class NullScope : IDisposable
        {
            public static NullScope Instance { get; } = new NullScope();
            public void Dispose() { }
            private NullScope() { }
        }
    }
}
