namespace ImageDealer.Monitoring;

/// <summary>
/// A point-in-time snapshot of system and process performance metrics.
/// </summary>
public sealed record SystemMetricsSnapshot
{
    public DateTime Timestamp { get; init; }

    // ── System-wide ──────────────────────────────────────────────────────────
    /// <summary>Total CPU utilisation across all logical cores (0–100 %).</summary>
    public double SystemCpuPercent { get; init; }

    /// <summary>Total physical RAM installed, in MB.</summary>
    public long TotalRamMB { get; init; }

    /// <summary>Physical RAM currently in use by the OS, in MB.</summary>
    public long UsedRamMB { get; init; }

    /// <summary>Physical RAM available, in MB.</summary>
    public long AvailableRamMB { get; init; }

    /// <summary>RAM utilisation (0–100 %).</summary>
    public double RamUsagePercent => TotalRamMB > 0 ? UsedRamMB * 100.0 / TotalRamMB : 0;

    // ── This process ─────────────────────────────────────────────────────────
    /// <summary>CPU time used by this process since the previous sample (0–100 %, wall-clock).</summary>
    public double ProcessCpuPercent { get; init; }

    /// <summary>Working set (physical pages mapped to this process), in MB.</summary>
    public long ProcessWorkingSetMB { get; init; }

    /// <summary>Private bytes committed by this process (incl. virtual), in MB.</summary>
    public long ProcessPrivateMemoryMB { get; init; }

    /// <summary>Managed .NET heap size, in MB.</summary>
    public long GcHeapMB { get; init; }

    /// <summary>Number of active threads in this process.</summary>
    public int ThreadCount { get; init; }

    // ── GC pressure ──────────────────────────────────────────────────────────
    /// <summary>GC collections since last snapshot (gen 0 / 1 / 2).</summary>
    public int DeltaGen0 { get; init; }
    public int DeltaGen1 { get; init; }
    public int DeltaGen2 { get; init; }
}