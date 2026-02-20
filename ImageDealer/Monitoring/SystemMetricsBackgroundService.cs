using ImageDealer.Logging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Monitoring;

/// <summary>
/// Hosted service that samples system metrics on a fixed interval and writes
/// them to the <see cref="FileLogger"/> alongside your compression/upload logs.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public class SystemMetricsBackgroundService : BackgroundService
{
    private readonly SystemMetricsCollector _collector;
    private readonly FileLogger _fileLogger;
    private readonly ILogger<SystemMetricsBackgroundService> _logger;

    /// <summary>How often to sample.  Defaults to 10 seconds.</summary>
    public TimeSpan SampleInterval { get; init; } = TimeSpan.FromSeconds(10);

    public SystemMetricsBackgroundService(
        SystemMetricsCollector collector,
        [FromKeyedServices("metrics")] FileLogger fileLogger,
        ILogger<SystemMetricsBackgroundService> logger)
    {
        _collector = collector;
        _fileLogger = fileLogger;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("System metrics monitor starting (interval: {Interval}s)", SampleInterval.TotalSeconds);

        // Discard the very first snapshot — CPU delta is always 0 on sample #1
        _collector.Collect();

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(SampleInterval, stoppingToken);

            try
            {
                var snap = _collector.Collect();
                _fileLogger.LogSystemMetrics(snap);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to collect system metrics");
            }
        }

        _logger.LogInformation("System metrics monitor stopped");
    }
}