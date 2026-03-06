using System.Threading.Tasks;
using ImageDealer;

namespace ImageDealer.Tests;

public class GlobalExceptionLoggingTests
{
    [Fact]
    public void LogUnhandled_WritesExpectedLine()
    {
        var basePath = Path.Combine(Path.GetTempPath(), "ImageDealerUnhandledTests", Guid.NewGuid().ToString("N"));
        var logPath = Path.Combine(basePath, "unhandled.log");

        var ex = new InvalidOperationException("boom");
        var args = new UnhandledExceptionEventArgs(ex, isTerminating: true);

        GlobalExceptionLogging.LogUnhandled(logPath, args);

        Assert.True(File.Exists(logPath));
        var lines = File.ReadAllLines(logPath);
        Assert.Contains(lines, l => l.Contains("[UNHANDLED]") && l.Contains("boom"));
    }

    [Fact]
    public async Task LogUnobserved_WritesExpectedLine()
    {
        var basePath = Path.Combine(Path.GetTempPath(), "ImageDealerUnobservedTests", Guid.NewGuid().ToString("N"));
        var logPath = Path.Combine(basePath, "unobserved.log");

        var task = Task.Run(() => throw new InvalidOperationException("unobserved"));
        try { await task; } catch { }

        var aggregate = task.Exception ?? new AggregateException(new InvalidOperationException("unobserved"));
        var args = new UnobservedTaskExceptionEventArgs(aggregate);

        GlobalExceptionLogging.LogUnobserved(logPath, args);

        Assert.True(File.Exists(logPath));
        var lines = await File.ReadAllLinesAsync(logPath);
        Assert.Contains(lines, l => l.Contains("[UNOBSERVED]") && l.Contains("unobserved"));
    }
}

