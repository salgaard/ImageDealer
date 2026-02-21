using ImageDealer.Logging;
using ImageDealer.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Monitoring;

public class SystemMetricsBackgroundService : BackgroundService
{
    private readonly SystemMetricsCollector _collector;
    private readonly FileLogger _fileLogger;
    private readonly ILogger<SystemMetricsBackgroundService> _logger;
    private readonly TimeSpan _sampleInterval;

    public SystemMetricsBackgroundService(
    SystemMetricsCollector collector,
    [FromKeyedServices("metrics")] FileLogger fileLogger,
    ILogger<SystemMetricsBackgroundService> logger,
    ImageDealerConfiguration options)
    {
        _collector = collector;
        _fileLogger = fileLogger;
        _logger = logger;
        _sampleInterval = TimeSpan.FromSeconds(options.MetricsSampleIntervalSeconds);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("System metrics monitor starting (interval: {Interval}s)", _sampleInterval.TotalSeconds);
        _collector.Collect();

        using var timer = new PeriodicTimer(_sampleInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                _fileLogger.LogSystemMetrics(_collector.Collect());
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to collect system metrics");
            }
        }

        _logger.LogInformation("System metrics monitor stopped");
    }
}