using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Monitoring;

/// <summary>
/// Samples CPU, RAM and process metrics.  CPU percentage is computed as a
/// delta between successive calls, so the first call always returns 0 % for
/// CPU — subsequent calls return the real value.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SystemMetricsCollector : IDisposable
{
    private readonly ILogger<SystemMetricsCollector> _logger;
    private readonly Process _currentProcess;

    // State for CPU delta calculation
    private TimeSpan _lastProcessorTime = TimeSpan.Zero;
    private DateTime _lastSampleTime = DateTime.MinValue;

    // State for GC delta calculation
    private int _lastGen0 = GC.CollectionCount(0);
    private int _lastGen1 = GC.CollectionCount(1);
    private int _lastGen2 = GC.CollectionCount(2);

    // System-wide CPU — Windows PerformanceCounter, lazily created
    private PerformanceCounter? _cpuCounter;

    public SystemMetricsCollector(ILogger<SystemMetricsCollector> logger)
    {
        _logger = logger;
        _currentProcess = Process.GetCurrentProcess();

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            try
            {
                _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", readOnly: true);
                // First call always returns 0 — discard it now so the first real sample is accurate
                _ = _cpuCounter.NextValue();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not initialise system CPU PerformanceCounter — system CPU % will show 0");
                _cpuCounter = null;
            }
        }
    }

    /// <summary>
    /// Collects a fresh snapshot.  Safe to call from multiple threads
    /// (internally synchronised on <c>this</c> for the delta state).
    /// </summary>
    public SystemMetricsSnapshot Collect()
    {
        lock (this)
        {
            _currentProcess.Refresh();

            var now = DateTime.UtcNow;

            // ── System CPU ────────────────────────────────────────────────────
            double systemCpu = 0;
            if (_cpuCounter != null)
            {
                try { systemCpu = Math.Round(_cpuCounter.NextValue(), 1); }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to read system CPU counter");
                }
            }

            // ── Process CPU (delta) ───────────────────────────────────────────
            double processCpu = 0;
            var currentProcessorTime = _currentProcess.TotalProcessorTime;
            if (_lastSampleTime != DateTime.MinValue)
            {
                var wallElapsed = (now - _lastSampleTime).TotalMilliseconds;
                var cpuElapsed = (currentProcessorTime - _lastProcessorTime).TotalMilliseconds;
                var logicalCores = Environment.ProcessorCount;

                if (wallElapsed > 0)
                    processCpu = Math.Round(cpuElapsed / (wallElapsed * logicalCores) * 100.0, 1);
            }

            _lastProcessorTime = currentProcessorTime;
            _lastSampleTime = now;

            // ── Memory ────────────────────────────────────────────────────────
            GetRamInfo(out long totalRamMB, out long availableRamMB);
            long usedRamMB = totalRamMB - availableRamMB;

            long workingSetMB = _currentProcess.WorkingSet64 / (1024 * 1024);
            long privateMemMB = _currentProcess.PrivateMemorySize64 / (1024 * 1024);
            long gcHeapMB = GC.GetTotalMemory(forceFullCollection: false) / (1024 * 1024);

            // ── GC deltas ─────────────────────────────────────────────────────
            int gen0 = GC.CollectionCount(0);
            int gen1 = GC.CollectionCount(1);
            int gen2 = GC.CollectionCount(2);

            var snapshot = new SystemMetricsSnapshot
            {
                Timestamp = now,
                SystemCpuPercent = systemCpu,
                TotalRamMB = totalRamMB,
                UsedRamMB = usedRamMB,
                AvailableRamMB = availableRamMB,
                ProcessCpuPercent = processCpu,
                ProcessWorkingSetMB = workingSetMB,
                ProcessPrivateMemoryMB = privateMemMB,
                GcHeapMB = gcHeapMB,
                ThreadCount = _currentProcess.Threads.Count,
                DeltaGen0 = gen0 - _lastGen0,
                DeltaGen1 = gen1 - _lastGen1,
                DeltaGen2 = gen2 - _lastGen2,
            };

            _lastGen0 = gen0;
            _lastGen1 = gen1;
            _lastGen2 = gen2;

            return snapshot;
        }
    }

    // ── Windows / Linux RAM helpers ───────────────────────────────────────────

    private static void GetRamInfo(out long totalMB, out long availableMB)
    {
        totalMB = 0;
        availableMB = 0;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var status = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(status))
            {
                totalMB = (long)(status.ullTotalPhys / (1024 * 1024));
                availableMB = (long)(status.ullAvailPhys / (1024 * 1024));
            }
        }
        else
        {
            // Fallback: read /proc/meminfo on Linux
            try
            {
                var lines = File.ReadAllLines("/proc/meminfo");
                foreach (var line in lines)
                {
                    if (line.StartsWith("MemTotal:"))
                        totalMB = ParseKbLine(line) / 1024;
                    else if (line.StartsWith("MemAvailable:"))
                        availableMB = ParseKbLine(line) / 1024;
                }
            }
            catch { /* Unsupported platform — leave at 0 */ }
        }
    }

    private static long ParseKbLine(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], out var kb) ? kb : 0;
    }

    // ── P/Invoke ──────────────────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private sealed class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    public void Dispose()
    {
        _cpuCounter?.Dispose();
        _currentProcess.Dispose();
    }
}