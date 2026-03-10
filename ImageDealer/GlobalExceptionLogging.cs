using System;
using System.IO;
using System.Threading.Tasks;

namespace ImageDealer;

/// <summary>
/// Wires unhandled and unobserved exceptions to a dedicated log file so crashes
/// and task faults are recorded for diagnostics.
/// </summary>
internal static class GlobalExceptionLogging
{
    /// <summary>
    /// Registers global handlers that write unhandled and unobserved exceptions
    /// to a file under the configured logs directory.
    /// </summary>
    public static void Wire(string logsBaseDir, string unhandledLogFileName)
    {
        var fileName = string.IsNullOrWhiteSpace(unhandledLogFileName)
            ? "unhandled.log"
            : unhandledLogFileName;
        var unhandledLogPath = Path.Combine(logsBaseDir, fileName);

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                LogUnhandled(unhandledLogPath, e);
            }
            catch
            {
                // Intentional: do not fail when logging unhandled exceptions; avoid recursive crash
            }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try
            {
                LogUnobserved(unhandledLogPath, e);
            }
            catch
            {
                // Intentional: do not fail when logging unhandled exceptions; avoid recursive crash
            }

            e.SetObserved();
        };
    }

    /// <summary>Writes an unhandled exception to the log file; falls back to Console.Error if file write fails.</summary>
    internal static void LogUnhandled(string unhandledLogPath, UnhandledExceptionEventArgs e)
    {
        var ex = e.ExceptionObject as Exception;
        var message = $"[UNHANDLED] {DateTimeOffset.UtcNow:o} IsTerminating={e.IsTerminating} Exception={ex}";
        if (!TryWriteToFile(unhandledLogPath, message))
            Console.Error.WriteLine(message);
    }

    /// <summary>Writes an unobserved task exception to the log file; falls back to Console.Error if file write fails.</summary>
    internal static void LogUnobserved(string unhandledLogPath, UnobservedTaskExceptionEventArgs e)
    {
        var message = $"[UNOBSERVED] {DateTimeOffset.UtcNow:o} Exception={e.Exception}";
        if (!TryWriteToFile(unhandledLogPath, message))
            Console.Error.WriteLine(message);
    }

    private static bool TryWriteToFile(string unhandledLogPath, string message)
    {
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                var dir = Path.GetDirectoryName(unhandledLogPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.AppendAllLines(unhandledLogPath, new[] { message });
                return true;
            }
            catch (IOException) when (attempt < 2)
            {
                System.Threading.Thread.Sleep(50);
            }
        }
        return false;
    }
}

