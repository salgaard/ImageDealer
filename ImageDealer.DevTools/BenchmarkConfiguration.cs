namespace ImageDealer.DevTools;

/// <summary>Configuration for DevTools benchmark modes (multi-batch seeding from a test images folder).</summary>
public class BenchmarkConfiguration
{
    public const string SectionName = "DevTools:Benchmark";

    /// <summary>Path to the folder containing test images to copy into incoming.</summary>
    public string TestImagesPath { get; set; } = string.Empty;

    /// <summary>Interval in seconds between batches.</summary>
    public double TestIntervalSeconds { get; set; }

    /// <summary>Number of images per batch.</summary>
    public int BatchSize { get; set; }

    /// <summary>Default number of batches when --batches is not passed.</summary>
    public int BenchmarkBatches { get; set; } = 1;
}
