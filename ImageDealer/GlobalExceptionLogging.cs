using System;
using System.IO;
using System.Threading.Tasks;

namespace ImageDealer;

internal static class GlobalExceptionLogging
{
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
                var ex = e.ExceptionObject as Exception;
                var message = $"[UNHANDLED] {DateTimeOffset.UtcNow:o} IsTerminating={e.IsTerminating} Exception={ex}";
                Directory.CreateDirectory(Path.GetDirectoryName(unhandledLogPath)!);
                File.AppendAllLines(unhandledLogPath, new[] { message });
            }
            catch
            {
                // Last-chance logging should never throw
            }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try
            {
                var message = $"[UNOBSERVED] {DateTimeOffset.UtcNow:o} Exception={e.Exception}";
                Directory.CreateDirectory(Path.GetDirectoryName(unhandledLogPath)!);
                File.AppendAllLines(unhandledLogPath, new[] { message });
            }
            catch
            {
            }

            e.SetObserved();
        };
    }
}

