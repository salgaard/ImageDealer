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
            }

            e.SetObserved();
        };
    }

    internal static void LogUnhandled(string unhandledLogPath, UnhandledExceptionEventArgs e)
    {
        var ex = e.ExceptionObject as Exception;
        var message = $"[UNHANDLED] {DateTimeOffset.UtcNow:o} IsTerminating={e.IsTerminating} Exception={ex}";
        Directory.CreateDirectory(Path.GetDirectoryName(unhandledLogPath)!);
        File.AppendAllLines(unhandledLogPath, new[] { message });
    }

    internal static void LogUnobserved(string unhandledLogPath, UnobservedTaskExceptionEventArgs e)
    {
        var message = $"[UNOBSERVED] {DateTimeOffset.UtcNow:o} Exception={e.Exception}";
        Directory.CreateDirectory(Path.GetDirectoryName(unhandledLogPath)!);
        File.AppendAllLines(unhandledLogPath, new[] { message });
    }
}

