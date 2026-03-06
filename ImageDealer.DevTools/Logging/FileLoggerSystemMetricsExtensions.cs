using ImageDealer.DevTools.Monitoring;

namespace ImageDealer.DevTools.Logging;

/// <summary>
/// Extension methods to write a <see cref="SystemMetricsSnapshot"/> as a
/// single formatted line to a <see cref="FileLogger"/>.
/// </summary>
public static class FileLoggerSystemMetricsExtensions
{
    private const string Tag = "SYS";

    /// <summary>Writes the system metrics snapshot as a formatted line to the file logger.</summary>
    public static void LogSystemMetrics(this FileLogger logger, SystemMetricsSnapshot s)
    {
        var line = string.Format(
            "CPU sys={0,5:F1}% proc={1,5:F1}% | " +
            "RAM {2,6}/{3,6} MB ({4,4:F1}%) | " +
            "Proc WS={5,4}MB priv={6,4}MB gc={7,3}MB | " +
            "Threads={8,3} | " +
            "GC Δ0={9} Δ1={10} Δ2={11}",
            s.SystemCpuPercent,
            s.ProcessCpuPercent,
            s.UsedRamMB,
            s.TotalRamMB,
            s.RamUsagePercent,
            s.ProcessWorkingSetMB,
            s.ProcessPrivateMemoryMB,
            s.GcHeapMB,
            s.ThreadCount,
            s.DeltaGen0,
            s.DeltaGen1,
            s.DeltaGen2);

        logger.Log(line, Tag);
    }
}
