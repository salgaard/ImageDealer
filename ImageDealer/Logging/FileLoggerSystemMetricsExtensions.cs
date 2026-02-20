using ImageDealer.Monitoring;

namespace ImageDealer.Logging;

/// <summary>
/// Extends <see cref="FileLogger"/> with system/process metric logging,
/// keeping the same columnar format used for compression and upload results.
/// </summary>
public static class FileLoggerSystemMetricsExtensions
{
    private const string Tag = "SYS";

    /// <summary>
    /// Writes a single-line metrics snapshot to the performance log.
    /// Format is designed to line up with <c>LogCompressionResult</c> visually.
    ///
    /// Example output:
    /// <code>
    /// SYS | CPU sys=47.3% proc=12.1% | RAM 14512/32768 MB (44.3%) | Proc WS=412MB priv=380MB gc=85MB | Threads=24 | GC Δ0=3 Δ1=0 Δ2=0
    /// </code>
    /// </summary>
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

    /// <summary>
    /// Logs a human-readable summary banner, e.g. when a batch starts/ends,
    /// so you can correlate spikes in the log with processing activity.
    /// </summary>
    public static void LogSystemMetricsBanner(this FileLogger logger, string label)
    {
        logger.Log($"── {label} ──────────────────────────────────────────────────", Tag);
    }
}