# ImageDealer.DevTools

Development tools for benchmarking and performance logging of the ImageDealer pipeline. Invoked via the main ImageDealer executable when benchmark flags are passed.

## How to Run

DevTools runs through the main app. From the ImageDealer output directory:

```bash
ImageDealer --benchmark-compress
ImageDealer --benchmark-upload
ImageDealer --benchmark-algorithm
```

Or run from the project directory with `dotnet run`:

```bash
cd ImageDealer
dotnet run -- --benchmark-compress
```

## Benchmark Modes

| Mode | Flag | Source folder | What it does |
|------|------|---------------|--------------|
| **Compress** | `--benchmark-compress` | `incoming` (default) | Runs compression batch with performance logging. Uses fake S3 upload (no network). |
| **Upload** | `--benchmark-upload` | `uploadable` (default) | Runs upload batch with performance logging. Uses fake product update queue. |
| **Algorithm** | `--benchmark-algorithm` | `incoming` (default) | Benchmarks compression algorithm per file (quality/size comparison). |

## Options

| Option | Description |
|--------|-------------|
| `--folder <path>` | Override source folder (e.g. `incoming`, `uploadable`). Relative to `ImageDealer:BasePath`. |
| `--batches <N>` | Run N batches instead of one. Copies from `DevTools:Benchmark:TestImagesPath` into `incoming`, processes each batch, waits `TestIntervalSeconds` between batches. Compress and algorithm modes only. |

## Multi-Batch Mode

When `--batches N` is used (or `DevTools:Benchmark:BenchmarkBatches` > 1 in config), the benchmark runs multiple batches:

1. Reads images from `DevTools:Benchmark:TestImagesPath`
2. For each of N batches:
   - Copies `DevTools:Benchmark:BatchSize` images into `incoming` (cycling through the source folder)
   - Runs the benchmark on that batch
   - Waits `DevTools:Benchmark:TestIntervalSeconds` before the next batch
3. Exits after N batches

**Example:**

```bash
ImageDealer --benchmark-compress --batches 10
```

Uses `TestImagesPath`, `BatchSize`, and `TestIntervalSeconds` from `DevTools:Benchmark` in your `appsettings` (e.g. `appsettings.Development.json`).

## Configuration

DevTools uses the same configuration as the main app. Relevant sections:

**`ImageDealer`** – Base path and folder names:

```json
"ImageDealer": {
  "BasePath": "C:\\ImageDealerImages",
  "IncomingFolder": "incoming",
  "UploadableFolder": "uploadable",
  "CompressionBatchSize": 3
}
```

**`DevTools:Benchmark`** – For multi-batch mode:

```json
"DevTools": {
  "Benchmark": {
    "TestImagesPath": "C:\\ImageDealerImages\\incoming_saved",
    "TestIntervalSeconds": 0.5,
    "BatchSize": 3,
    "BenchmarkBatches": 5
  }
}
```

- `BenchmarkBatches`: Default number of batches when `--batches` is not passed. Set to 1 for single-batch (default).
- `--batches N` overrides `BenchmarkBatches`.

## Auto-Feed Mode (Production Pipeline Testing)

Run the full ImageDealer pipeline with automatic image input for testing without a real inspection program. The feeder continuously copies images from `DevTools:Benchmark:TestImagesPath` into `incoming/` at the configured interval.

**Enable via config** – Set `DevTools:AutoFeed:Enabled: true` in `appsettings.Development.json` (or any environment override).

**Enable via CLI** – Pass `--dev-auto-feed` when starting the app:

```bash
ImageDealer --dev-auto-feed
```

Uses `DevTools:Benchmark` (TestImagesPath, BatchSize, TestIntervalSeconds). The real compression and upload pipeline processes the copied images.

## Output

Logs are written to `{BasePath}/logs/` (e.g. `C:\TriVision\ImageDealer\Images\logs\` with default BasePath):

- `compression.log` – Per-file compression timing and sizes
- `upload.log` – Per-file upload timing
- `algorithm.log` – Algorithm benchmark results (quality, file sizes)

Console output shows total elapsed time and per-batch timing when using multi-batch mode.
