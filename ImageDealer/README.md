# ImageDealer Service

This document covers building, deploying, and managing the **ImageDealer** Windows Service.

---

## Overview

The ImageDealer service is a .NET 10 Worker Service that:

- **Watches** the `incoming/` folder for new images (via `FileSystemWatcher` + periodic polling)
- **Compresses** images using NetVips (with System.Drawing fallback) to JPEG or JPEG-XL
- **Uploads** compressed images to Amazon S3 using presigned POST URLs
- **Updates** product records in the ImageDealer API with the resulting S3 image URLs (batched with persistence)
- **Authenticates** with Keycloak (OpenID Connect) with automatic token refresh
- **Communicates** with the optional ImageDealerUI via named pipes

For benchmarks, performance logging, and system metrics, use **ImageDealer.DevTools** (e.g. `ImageDealer.exe --benchmark-compress`). For pipeline testing without a real inspection program, enable auto-feed via `DevTools:AutoFeed:Enabled` or `--dev-auto-feed`.

---

## Environments

The service connects to cloud backend services that run on EC2 instances. Which endpoints are used depends on the active environment:


| Environment           | Keycloak                       | ImageDealer API                 | Config File                    |
| --------------------- | ------------------------------ | ------------------------------- | ------------------------------ |
| **Preview** (testing) | `preview.auth.pi.trivision.io` | `preview.apiv2.pi.trivision.io` | `appsettings.Preview.json`     |
| **Production**        | `auth.pi.trivision.io`         | `apiv2.pi.trivision.io`         | `appsettings.Production.json`  |
| **Development**       | localhost (containers)         | localhost (containers)          | `appsettings.Development.json` |


The environment is selected via the `DOTNET_ENVIRONMENT` environment variable on the target machine.

---

## Build & Publish

The project is configured for **single-file, self-contained** publishing targeting **win-x64**:

- `PublishSingleFile` — produces a single `ImageDealer.exe` (config files remain separate)
- `SelfContained` — bundles the .NET runtime; no runtime install on the target machine
- `RuntimeIdentifier` — `win-x64`
- `IncludeNativeLibrariesForSelfExtract` — native libraries (e.g. NetVips) are extracted at runtime

1. **Verify configuration**: Check the appropriate `appsettings.{Environment}.json` for correct Keycloak and API URLs before publishing.
2. **Open a terminal** in the root solution directory.
3. **Publish**:
  ```powershell
    dotnet publish .\ImageDealer\ImageDealer.csproj -c Release
  ```
4. **Output location**:
  `...\ImageDealer\bin\Release\net10.0\win-x64\publish\`

---

## Production Deployment

### Prerequisites

- The cloud services (Keycloak, ImageDealer API, Hasura, S3) must be running in the target environment
- The target machine needs internet access for ongoing S3 uploads (no .NET runtime install required — the service is self-contained)

### 1. Prepare Files on the Target Machine

- Copy the **contents** of the `publish` folder to: `C:\TriVision\ImageDealer\Service\`
- Copy `**deploy_script.ps1`** from the `scripts` folder to the target machine
- Create `**keycloak_secrets.txt**` in `C:\TriVision\ImageDealer\` with credentials for the target environment:

```
username: <keycloak username>
password: <keycloak password>
```

### 2. Verify Directory Structure

- **Service Executable**: `C:\TriVision\ImageDealer\Service\ImageDealer.exe`
- **Keycloak Secrets**: `C:\TriVision\ImageDealer\keycloak_secrets.txt`
- **Deployment Script**: Located anywhere accessible on the target machine

### 3. Run the Deployment Script

Open **PowerShell as Administrator** and execute:

```powershell
Set-ExecutionPolicy Bypass -Scope Process -Force
.\deploy_script.ps1
```

### What the Script Does

- **Pre-flight Check**: Validates that `C:\TriVision\ImageDealer\Service\ImageDealer.exe` exists
- **Security**: Grants the Windows `SYSTEM` account Full Control over the Service folder
- **Service Registration**: Creates or updates the `ImageDealer` Windows Service (binPath, description, start type). If the service is already running, it is stopped first so the updated binary takes effect, then started again.

---

## Service Management

Use these commands in an Admin PowerShell:


| Action       | Command                       |
| ------------ | ----------------------------- |
| Check Status | `Get-Service ImageDealer`     |
| Restart      | `Restart-Service ImageDealer` |
| Stop         | `Stop-Service ImageDealer`    |
| Start        | `sc.exe start ImageDealer`    |
| Delete       | `sc.exe delete ImageDealer`   |
| Query        | `sc.exe query ImageDealer`    |


---

## Service Architecture

### Background Services


| Service                               | Responsibility                                                                                                                                                                                    |
| ------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `ImageDealerBackgroundService`        | Watches `incoming/`, compresses images in batches, moves results to `uploadable/`                                                                                                                 |
| `ImageUploadBackgroundService`        | Watches `uploadable/`, uploads to S3, enqueues product updates                                                                                                                                    |
| `BatchedProductImageUpdateService`    | Batches S3 keys, sends product updates to API, persists failures for retry                                                                                                                        |
| `CompressionRetryBackgroundService`   | Periodically retries images from `compression_failed/` by moving them back to `incoming/` while auto-processing is enabled                                                                        |
| `UploadStagingRetryBackgroundService` | Retries failures that occurred when moving files into the upload folder (staging); runs when `UploadStagingFailedFolder` is configured                                                            |
| `UploadRetryBackgroundService`        | Retries S3 upload failures from `upload_failed/` by moving them back to `uploadable/` with per-file attempt limits and cooldown                                                                   |
| `DeadLetterRetryBackgroundService`    | Periodically moves dead-letter product update keys back for retry after `ProductUpdateDeadLetterCooldownSeconds` expires; removes from dead-letter, resets attempts, adds to failed, and enqueues |
| `KeycloakTokenRefreshService`         | Refreshes Keycloak auth token at ~80% of lifetime                                                                                                                                                 |
| `NamedPipeServer`                     | IPC for UI clients: `status`, `start-auto`, `stop-auto` commands + push updates                                                                                                                   |
| `TestImageFeederBackgroundService`   | *(When `DevTools:AutoFeed:Enabled` or `--dev-auto-feed`)* Copies test images from `DevTools:Benchmark:TestImagesPath` into `incoming/` at a configured interval                                                                 |


### Image Directories

```
C:\TriVision\ImageDealer\Images\
├── incoming/               # Raw images from inspection program (IncomingFolder)
├── compressing/            # Images currently being compressed (CompressingFolder)
├── compressed/             # Intermediate compressed files (CompressedFolder)
├── uploadable/             # Compressed images ready for S3 upload (UploadableFolder)
├── compression_failed/     # Compression failures, eligible for retry (CompressionFailedFolder)
├── upload_failed/          # S3 upload failures after retries (UploadFailedFolder)
└── upload_staging_failed/  # Staging failures when configured (UploadStagingFailedFolder)
```

---

## Offline and Network Loss Behavior

The service is designed to run safely on a production vision computer even when the internet, S3, or the ImageDealer API are temporarily unavailable. All image and product update work is persisted on disk so that no images or update requests are lost across outages, crashes, or reboots.

### Folders and JSON Files Used for Resilience

Under the configured `BasePath` (typically `C:\TriVision\ImageDealer\Images`), the service uses a set of folders and JSON files:

#### Image Folders


| Path (relative to `BasePath`)                               | Purpose during network loss                                                                                                                                                                                                                                            |
| ----------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `IncomingFolder` (e.g. `incoming/`)                         | Raw images from the inspection program. Files here are queued for compression.                                                                                                                                                                                         |
| `CompressingFolder` (e.g. `compressing/`)                   | Images currently being compressed. If the service crashes, files remain on disk and will be picked up on the next automatic cycle.                                                                                                                                     |
| `CompressedFolder` (e.g. `compressed/`)                     | Intermediate folder for compressed output before files are moved to `uploadable/`.                                                                                                                                                                                     |
| `UploadableFolder` (e.g. `uploadable/`)                     | Compressed images ready for upload. If the network or API is down, this folder will grow until connectivity is restored.                                                                                                                                               |
| `CompressionFailedFolder` (e.g. `compression_failed/`)      | Images where compression failed after the initial attempt. A dedicated retry service periodically moves a limited number of files back to `incoming/` while auto-processing is enabled.                                                                                |
| `UploadFailedFolder` (e.g. `upload_failed/`)                 | Images that failed S3 upload after retries. `UploadRetryBackgroundService` periodically moves eligible files back to `uploadable/` for retry (with per-file attempt limits and cooldown).                                                                              |
| `UploadStagingFailedFolder` (e.g. `upload_staging_failed/`)   | Optional separate folder for failures that occur when moving files into the upload folder (e.g. compressed → uploadable); falls back to `UploadFailedFolder` if not configured. When configured, `UploadStagingRetryBackgroundService` retries files from this folder. |


These folder names are configured in the `ImageDealer` section of `appsettings*.json` via `IncomingFolder`, `CompressingFolder`, `CompressedFolder`, `UploadableFolder`, `CompressionFailedFolder`, `UploadFailedFolder`, and `UploadStagingFailedFolder`.

#### Product Update JSON Files

Product image update requests are also persisted as JSON files in `BasePath`:


| File (config key)                                                            | Default filename                      | Description                                                                                                                                                                                                                                                                                 |
| ---------------------------------------------------------------------------- | ------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `PendingProductUpdatesFileName`                                               | `pending-product-updates.json`        | Set of S3 keys queued for product image updates but not yet confirmed by the API.                                                                                                                                                                                                           |
| `FailedProductUpdatesFileName`                                                | `failed-product-updates.json`         | S3 keys that failed batch updates but are still eligible for retry.                                                                                                                                                                                                                         |
| `ProductUpdateAttemptsFileName`                                               | `product-update-attempts.json`        | Tracks lifetime attempt counts per S3 key; used to decide when to stop retrying.                                                                                                                                                                                                            |
| `DeadLetterProductUpdatesFileName`                                           | `dead-letter-product-updates.json`    | Keys that exceeded the lifetime attempt limit or failed with non-retryable validation errors. Format: `{ "key": "iso-timestamp" }`. After `ProductUpdateDeadLetterCooldownSeconds`, `DeadLetterRetryBackgroundService` moves them back for retry.                                            |


The `BatchedProductImageUpdateService` is responsible for keeping these files in sync with in-memory queues and for resuming work after restarts.

#### JSON File Corruption Resilience

All product update and retry metadata JSON files are read and written through a shared `JsonFileHelper` that provides:

- **Encoding fallback**: When a file cannot be parsed as UTF-8 (e.g. it was saved as UTF-16 by another tool), the helper tries UTF-16 LE and UTF-16 BE before failing. BOM (byte order mark) is stripped when present.
- **Atomic writes**: Writes go to a temporary file first, then are moved atomically to the target path. If the service crashes mid-write, the original file remains intact.
- **Repair on corruption**: If a product update JSON file (pending, failed, dead-letter, attempts) is corrupted or invalid, the helper logs a warning, moves the corrupt file to a timestamped backup (e.g. `failed-product-updates.json.corrupt.20250310120000`), and resets the file to empty (`[]` or `{}`). The service continues without crashing.

This guards against the `'0x00' is an invalid start of a value` and similar JSON parse errors that can occur when files are corrupted, saved with the wrong encoding, or truncated by a crash.

#### Compression Retry Metadata


| Config key                         | Default filename            | Description                                                                                                                                                                                                                                     |
| ---------------------------------- | --------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `CompressionRetryMetadataFileName`  | `compression-retries.json`  | Tracks per-file attempt counts and last retry timestamp. After a file hits the max attempt limit, it enters a cooldown period (`CompressionRetryCooldownSeconds`). When the cooldown expires, attempts are reset and the file is retried again. |


This metadata is maintained by `CompressionRetryBackgroundService`. It uses the same JSON corruption resilience (atomic writes, encoding fallback) as the product update files.

#### Upload Retry Metadata


| Config key                    | Default filename         | Description                                                                                                                                                                                                                                |
| ----------------------------- | ------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `UploadRetryMetadataFileName` | `upload-retries.json`    | Tracks per-file attempt counts and last retry timestamp. After a file hits the max attempt limit, it enters a cooldown period (`UploadRetryCooldownSeconds`). When the cooldown expires, attempts are reset and the file is retried again. |


This metadata is maintained by `UploadRetryBackgroundService`. It uses the same JSON corruption resilience (atomic writes, encoding fallback) as the product update files.

### What Happens When the Network Is Down?

When S3 or the ImageDealer API cannot be reached (for example because the vision computer temporarily loses internet access), the system behaves as follows:

- **Compression continues locally**:
  - New images still flow from `incoming/` → `compressing/` → `compressed/` → `uploadable/` as long as auto-processing is enabled.
  - Compression work does not depend on external network calls.
- **Uploads back off and persist state**:
  - Upload attempts use `MaxRetryAttempts` and `UploadRetryDelayMs` from the `ImageDealer` configuration.
  - While the network is down, compressed files accumulate in `uploadable/`.
  - When S3 upload attempts are exhausted for a given file, it is moved to `upload_failed/`. `UploadRetryBackgroundService` periodically retries these files by moving them back to `uploadable/`. Files that hit the per-file attempt limit enter a cooldown; after `UploadRetryCooldownSeconds`, they are retried again. (Failures when moving files into the upload folder go to `upload_staging_failed/` when configured; `UploadStagingRetryBackgroundService` handles those.)
- **Product updates wait for connectivity**:
  - `BatchedProductImageUpdateService` checks `INetworkHealthService` and will skip and wait if `NetworkOnline` is false, avoiding unnecessary calls when the backend is unreachable.
  - S3 keys scheduled for product updates are written to the pending JSON file. Failed batches are moved into the failed JSON file and retried with exponential backoff based on `ProductUpdateRetryBaseDelayMs` and `ProductUpdateMaxRetries`.
  - After all attempts are exhausted or when a non-retryable validation error is returned, keys are written to the dead-letter JSON file. After `ProductUpdateDeadLetterCooldownSeconds`, `DeadLetterRetryBackgroundService` moves them back for retry.

Throughout this process, the `NamedPipeServer` exposes:

- The current counts of files in each folder (`Incoming`, `Compressing`, `Uploadable`, `CompressionFailed`, `UploadFailed`, `UploadStagingFailed`).
- The current sets of `PendingProductUpdateKeys`, `FailedProductUpdateKeys`, and `DeadLetterProductUpdateKeys`.
- The `NetworkOnline` flag and consecutive failure counters for the retry services.

These are surfaced to the UI via `StatusResponse`.

### Startup and Recovery Behavior

On service startup (including after a crash or machine reboot), the following recovery steps occur:

- **Image pipeline**:
  - Any files present in `incoming/`, `compressing/`, and `uploadable/` remain on disk and are picked up by the normal auto-processing loop. No special migration logic is required; the pipeline is inherently durable because it is folder-based.
  - `CompressionRetryBackgroundService` periodically scans `compression_failed/` and moves a limited batch of files back to `incoming/`, respecting per-file attempt limits. After max attempts, files enter a cooldown (`CompressionRetryCooldownSeconds`); when it expires, attempts reset and retries resume.
  - `UploadRetryBackgroundService` periodically scans `upload_failed/` (S3 upload failures) and moves a limited batch back to `uploadable/`, with per-file attempt limits and cooldown-based reset. `UploadStagingRetryBackgroundService` runs only when `UploadStagingFailedFolder` is configured; it retries files that failed to be moved into the upload folder (staging failures), with no per-file limits.
- **Product image updates**:
  - `BatchedProductImageUpdateService` reloads `PendingProductUpdatesFileName` and `FailedProductUpdatesFileName` at startup and re-enqueues all keys into its in-memory channel, deduplicating as needed.
  - As batches succeed, keys are removed from both pending and failed JSON files, and their lifetime attempt counters in `ProductUpdateAttemptsFileName` are reset.
  - Keys in the dead-letter JSON file are retried after `ProductUpdateDeadLetterCooldownSeconds` expires. `DeadLetterRetryBackgroundService` removes them from dead-letter, resets attempts, adds them to failed, and enqueues them for another round of retries.

This design provides **at-least-once delivery** for product update operations: under repeated failures the same key may be retried multiple times, but successful updates are persisted and removed from pending/failed sets.

### Configuration Knobs Related to Offline Behavior

The following `ImageDealer` configuration values directly influence offline and retry behavior (see the Configuration Reference below for defaults):

- `MaxRetryAttempts` and `UploadRetryDelayMs` — control how many times, and how often, uploads are retried before files are moved to failure folders.
- `ProductUpdateBatchSize` and `ProductUpdateFlushIntervalMs` — determine how quickly product updates are batched and sent once connectivity is available.
- `ProductUpdateMaxRetries` and `ProductUpdateRetryBaseDelayMs` — control short-term retry behavior (per batch) with exponential backoff.
- `ProductUpdateMaxLifetimeAttempts` — caps the total number of attempts per S3 key before it is moved to the dead-letter JSON file.
- `MaxConsecutiveFailuresBeforeEscalation` — threshold for logging critical errors when background services experience many consecutive failures.
- `CompressionRetryMetadataFileName`, `CompressionFailedFolder`, and `CompressionRetryCooldownSeconds` — define where compression retry state is stored, which files are eligible for re-queueing, and how long to wait before resetting attempts after max retries.
- `UploadRetryMetadataFileName`, `UploadRetryCooldownSeconds` — same for upload retry.
- `ProductUpdateDeadLetterCooldownSeconds` — controls how long dead-letter keys wait before being moved back for retry.

Tuning these values allows you to balance throughput and aggressiveness of retries against network stability and backend capacity.

### Logging

The service uses **standard `ILogger<T>`** via Microsoft.Extensions.Logging (console, event log).

For performance logging and benchmarks (compression/upload timings, algorithm benchmarks, system metrics), use the **ImageDealer.DevTools** project: run `ImageDealer.exe --benchmark-compress`, `--benchmark-upload`, or `--benchmark-algorithm`. Logs are written to `logs/` under the configured `BasePath`.

---

## Configuration Reference

The service reads from `appsettings.json` with environment overrides (`appsettings.Production.json`, `appsettings.Preview.json`, etc.).

### `ImageDealer` Section


| Setting                                  | Description                                                                                                                    | Default                            |
| ---------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------ | ---------------------------------- |
| `BasePath`                               | Root path for image folders and JSON metadata                                                                                  | `C:\TriVision\ImageDealer\Images`  |
| `IncomingFolder`                         | Folder for newly arrived images from the inspection program                                                                    | `incoming`                         |
| `CompressingFolder`                      | Folder for images currently being compressed                                                                                   | `compressing`                      |
| `CompressedFolder`                       | Folder for intermediate compressed files (before upload)                                                                       | `compressed`                       |
| `UploadableFolder`                       | Folder for compressed files ready to upload to S3                                                                              | `uploadable`                       |
| `CompressionFailedFolder`                | Folder for images where compression failed and will be retried                                                                 | `compression_failed`               |
| `UploadFailedFolder`                     | Folder for images where upload to S3 failed after retries                                                                      | `upload_failed`                    |
| `UploadStagingFailedFolder`              | Folder for failures during upload staging (falls back to `UploadFailedFolder` if empty)                                        | `upload_staging_failed`            |
| `CompressionQuality`                     | JPEG quality (0–100)                                                                                                           | `70`                               |
| `TransparencyBackground`                 | RGB background for transparent images                                                                                          | `[255, 255, 255]`                  |
| `MaxConcurrentCompressions`              | Maximum parallel compression operations                                                                                        | `2`                                |
| `MaxConcurrentUploads`                   | Maximum parallel upload operations                                                                                             | `10`                               |
| `UploadRetryDelayMs`                     | Delay between individual upload retry attempts (milliseconds)                                                                  | `5000`                             |
| `MaxRetryAttempts`                       | Number of upload retry attempts before moving to failure folder                                                                | `3`                                |
| `CompressionBatchSize`                   | Number of files processed per compression batch                                                                                | `6`                                |
| `UploadBatchSize`                        | Number of files processed per upload batch                                                                                     | `8`                                |
| `NamedPipeName`                          | Named pipe name for UI IPC                                                                                                     | `ImageDealerPipe`                  |
| `CompressionBatchDelayMs`                | Optional delay between compression batches (milliseconds)                                                                      | `0`                                |
| `ProductUpdateBatchSize`                 | S3 keys per product image update batch                                                                                         | `50`                               |
| `ProductUpdateFlushIntervalMs`           | Max wait before flushing a partial product update batch (milliseconds)                                                         | `5000`                             |
| `ProductUpdateMaxRetries`                | Max retry attempts per batch before persisting to failed JSON                                                                  | `3`                                |
| `ProductUpdateRetryBaseDelayMs`          | Base delay for product update exponential backoff (milliseconds)                                                               | `2000`                             |
| `NetworkHealthCheckIntervalSeconds`      | Interval between network health checks (seconds)                                                                               | `30`                               |
| `NetworkHealthFailureThreshold`          | Number of consecutive failed checks before considering the network offline                                                     | `3`                                |
| `NetworkHealthRelativeEndpoint`          | Relative endpoint used for network health checks                                                                               | `/health`                          |
| `ProductUpdateMaxLifetimeAttempts`       | Max lifetime attempts per S3 key before moving to dead-letter JSON                                                             | `20`                               |
| `MaxConsecutiveFailuresBeforeEscalation` | Consecutive failure threshold before logging a critical error                                                                  | `10`                               |
| `PendingProductUpdatesFileName`          | JSON file name for pending product update keys                                                                                 | `pending-product-updates.json`     |
| `FailedProductUpdatesFileName`           | JSON file name for failed-but-retryable product update keys                                                                    | `failed-product-updates.json`      |
| `ProductUpdateAttemptsFileName`          | JSON file name for tracking lifetime attempt counts per key                                                                    | `product-update-attempts.json`     |
| `DeadLetterProductUpdatesFileName`       | JSON file name for dead-letter product update keys; format `{ "key": "iso-timestamp" }` (retried after cooldown)               | `dead-letter-product-updates.json` |
| `ProductUpdateDeadLetterCooldownSeconds` | Seconds to wait before moving dead-letter keys back for retry (Development: 10, Production/Preview: 3600)                      | `3600`                             |
| `CompressionRetryMetadataFileName`       | JSON file name for compression retry attempt counts and timestamps                                                             | `compression-retries.json`         |
| `UploadRetryMetadataFileName`            | JSON file name for upload retry attempt counts and timestamps                                                                  | `upload-retries.json`              |
| `CompressionRetryCooldownSeconds`        | Seconds to wait after max attempts before resetting and retrying a compression-failed file (Development: 10, Production: 3600) | `3600`                             |
| `UploadRetryCooldownSeconds`             | Seconds to wait after max attempts before resetting and retrying an upload-failed file (Development: 10, Production: 3600)     | `3600`                             |
| `UnhandledLogFileName`                   | File name for unhandled error log entries                                                                                      | `unhandled.log`                    |


### `DevTools` Section

| Setting | Description | Default |
|---------|-------------|---------|
| `DevTools:AutoFeed:Enabled` | Enable auto-feed (copies test images into `incoming/` for pipeline testing) | `false` |
| `DevTools:Benchmark:TestImagesPath` | Source folder for test images | - |
| `DevTools:Benchmark:TestIntervalSeconds` | Interval between batches (seconds) | `0.5` |
| `DevTools:Benchmark:BatchSize` | Number of images per batch | `3` |
| `DevTools:Benchmark:BenchmarkBatches` | Default batches for `--benchmark-* --batches` | `1` |

`ImageDealer:MetricsSampleIntervalSeconds` is used by DevTools when running benchmarks. See [ImageDealer.DevTools/README.md](../ImageDealer.DevTools/README.md) for benchmarks and performance logging.


### `Keycloak` Section


| Setting        | Description                                 |
| -------------- | ------------------------------------------- |
| `BaseAddress`  | Keycloak server URL (environment-dependent) |
| `AuthEndpoint` | OpenID Connect token endpoint               |
| `ClientId`     | Keycloak client ID                          |


### `KeycloakSecretsFilePath` (root-level)


| Setting                   | Description                                                                                                                | Default                   |
| ------------------------- | -------------------------------------------------------------------------------------------------------------------------- | ------------------------- |
| `KeycloakSecretsFilePath` | Path to file containing `username:` and `password:` lines for Keycloak service account (relative to application directory) | `../keycloak_secrets.txt` |


### `Api` Section


| Setting            | Description                                      |
| ------------------ | ------------------------------------------------ |
| `BaseAddress`      | ImageDealer API base URL (environment-dependent) |
| `S3UrlEndpoint`    | Presigned S3 upload URL endpoint                 |
| `ProductsEndpoint` | Product image update endpoint                    |


---

## Optional: UI Deployment

*(Refer to [ImageDealerUI README.md](https://github.com/trivision-christian/ImageDealer/blob/main/ImageDealerUI/README.md) for instructions.)*

The **ImageDealerUI** is a separate, optional WPF application. If needed, publish it separately and place it in:
`C:\TriVision\ImageDealer\UI\`

*(The ImageDealer service is self-contained and requires no runtime install. The UI has its own runtime requirements — see the ImageDealerUI README.)*

---

## Recommended Directory Structure

```text
C:\TriVision\ImageDealer\
├── keycloak_secrets.txt
├── Service\              <-- ImageDealer Windows Service
├── UI\                   <-- ImageDealerUI (optional)
└── Images\               <-- BasePath
    ├── incoming\               <-- IncomingFolder
    ├── compressing\            <-- CompressingFolder
    ├── compressed\             <-- CompressedFolder
    ├── uploadable\             <-- UploadableFolder
    ├── compression_failed\     <-- CompressionFailedFolder
    ├── upload_failed\           <-- UploadFailedFolder
    └── upload_staging_failed\   <-- UploadStagingFailedFolder (optional)
    (JSON metadata: pending-product-updates.json, failed-product-updates.json,
     product-update-attempts.json, dead-letter-product-updates.json,
     compression-retries.json, upload-retries.json)
```

