namespace ImageDealer.DevTools.Monitoring;

/// <summary>
/// Immutable snapshot of system and process metrics (CPU, RAM, GC, threads)
/// at a point in time for logging or diagnostics.
/// </summary>
public sealed record SystemMetricsSnapshot
{
    public DateTime Timestamp { get; init; }
    public double SystemCpuPercent { get; init; }
    public long TotalRamMB { get; init; }
    public long UsedRamMB { get; init; }
    public long AvailableRamMB { get; init; }

    /// <summary>Used RAM as percentage of total.</summary>
    public double RamUsagePercent => TotalRamMB > 0 ? UsedRamMB * 100.0 / TotalRamMB : 0;

    public double ProcessCpuPercent { get; init; }
    public long ProcessWorkingSetMB { get; init; }
    public long ProcessPrivateMemoryMB { get; init; }
    public long GcHeapMB { get; init; }
    public int ThreadCount { get; init; }
    public int DeltaGen0 { get; init; }
    public int DeltaGen1 { get; init; }
    public int DeltaGen2 { get; init; }
}
