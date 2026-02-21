using ImageDealer.Monitoring;

namespace ImageDealer.Logging;

public static class FileLoggerSystemMetricsExtensions
{
    private const string Tag = "SYS";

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