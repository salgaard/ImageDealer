# Image Management System

Automated image compression and synchronization system for product images from vision computers to Amazon S3.

*(Refer to [Service README.md](https://github.com/trivision-christian/ImageDealer/blob/main/ImageDealer/README.md) and [UI README.md](https://github.com/trivision-christian/ImageDealer/blob/main/ImageDealerUI/README.md) for deployment instructions of the Worker Service and the UI respectively.)*

---

## Table of Contents

- [Overview](#overview)
- [Background](#background)
- [Solution Structure](#solution-structure)
- [Architecture](#architecture)
- [Environments](#environments)
- [Prerequisites](#prerequisites)
- [Local Development](#local-development)
- [Production Deployment](#production-deployment)
- [Configuration](#configuration)
- [Technical Challenges](#technical-challenges)
- [Storage Optimization](#storage-optimization)

---

## Overview

This system automatically compresses and synchronizes product images from customer vision computers to Amazon S3. Implemented as a Windows service, it runs offline 24/7 and compresses images saved by the inspection program. When internet connectivity and sufficient resources are available, images are automatically uploaded to S3 using presigned URLs retrieved from an API, and product records are updated with the resulting S3 URLs via a batched update mechanism.

---

## Background

Users of the PI platform can currently view production and quality data but lack access to the underlying images. This system addresses that gap by automatically synchronizing images from vision computers to cloud storage, making them available in the PI platform alongside existing data.

---

## Solution Structure

The solution (`ImageDealer.slnx`) contains four projects:

| Project | Type | Target | Description |
|---------|------|--------|-------------|
| **ImageDealer** | .NET Worker Service | `net10.0` | Core service: image compression, S3 upload, product updates, Keycloak auth |
| **ImageDealerUI** | WPF Application | `net10.0-windows` | Status monitoring and control UI communicating via named pipes |
| **ImageDealer.DevTools** | Class Library | `net10.0` | Benchmarks, performance logging, system metrics, auto-feed for testing |
| **Shared** | Class Library (NuGet) | `net10.0` | Shared contracts, serialization contexts, and pipe protocol types |

The **Shared** library is published as a NuGet package (`ImageDealer-Shared-Library`) via a GitHub Actions workflow.

---

## Architecture

1. **ImageDealerBackgroundService** watches `incoming/` via `FileSystemWatcher` + polling, moves files to `compressing/`, compresses them, and places results in `uploadable/`.
2. **ImageUploadBackgroundService** watches `uploadable/`, uploads to S3 via presigned POST URLs, and enqueues S3 keys into the product update queue.
3. **BatchedProductImageUpdateService** collects S3 keys, batches them by size and flush interval, and calls the Products API to update product records. Failed keys are persisted to `failed-product-updates.json` and retried on next startup.
4. **NamedPipeServer** exposes `status`, `start-auto`, and `stop-auto` commands and pushes live status updates to connected UI clients.

### Technology Stack

| Component | Technology | Rationale |
|-----------|-----------|-----------|
| Windows Service | .NET 10 Worker Service | Continuous operation, async programming, resource control |
| Image Compression | NetVips + System.Drawing | High-performance compression with fallback; JPEG and JPEG-XL support |
| UI | .NET WPF | Status display, touch-optimized, manual control |
| Service-UI IPC | Named Pipes | Lightweight, secure inter-process communication |
| Authentication | Keycloak (OpenID Connect) | JWT-based auth with automatic token refresh |
| Cloud Storage | Amazon S3 | Scalable storage with presigned URLs for secure uploads |
| Product Updates | ImageDealer API (`/api/Products/`) | Batch updating product records with S3 image URLs |
| System Metrics | PerformanceCounter + GC (DevTools) | CPU, memory, GC, and thread monitoring when running benchmarks |
| Performance Logging | Custom FileLogger (DevTools) | Async queue-based log files for compression/upload/algorithm benchmarks |
| Shared Library | NuGet (GitHub Actions) | Shared contracts and serialization between service and UI |

### Directory Structure (Production)

```
C:\TriVision\ImageDealer\
├── Images\                    # BasePath (default)
│   ├── incoming/               # Raw images from inspection (IncomingFolder)
│   ├── compressing/           # Images currently being compressed (CompressingFolder)
│   ├── compressed/            # Intermediate compressed files (CompressedFolder)
│   ├── uploadable/            # Files ready for S3 upload (UploadableFolder)
│   ├── compression_failed/    # Compression failures, eligible for retry (CompressionFailedFolder)
│   ├── upload_failed/         # S3 upload failures after retries (UploadFailedFolder)
│   └── upload_staging_failed/ # Staging failures when configured (UploadStagingFailedFolder)
│   # JSON metadata: pending-product-updates.json, failed-product-updates.json,
│   # product-update-attempts.json, dead-letter-product-updates.json,
│   # compression-retries.json, upload-retries.json
├── Service\                    # ImageDealer Windows Service
└── UI\                         # ImageDealerUI WPF Application (optional)
```

### Background Services

| Service | Role |
|---------|------|
| `ImageDealerBackgroundService` | Watches `incoming/`, compresses batches into `uploadable/` |
| `ImageUploadBackgroundService` | Watches `uploadable/`, uploads to S3, enqueues product updates |
| `BatchedProductImageUpdateService` | Batches and sends product image updates to the API |
| `CompressionRetryBackgroundService` | Retries images from `compression_failed/` by moving them back to `incoming/` while auto-processing is enabled |
| `UploadStagingRetryBackgroundService` | Retries failures that occurred when moving files into the upload folder (staging); runs when `UploadStagingFailedFolder` is configured |
| `UploadRetryBackgroundService` | Retries S3 upload failures from `upload_failed/` by moving them back to `uploadable/` with per-file attempt limits and cooldown |
| `DeadLetterRetryBackgroundService` | Moves dead-letter product update keys back for retry after cooldown expires |
| `KeycloakTokenRefreshService` | Refreshes auth token at ~80% of lifetime |
| `NamedPipeServer` | IPC server for UI communication (status, start/stop auto) |
| `TestImageFeederBackgroundService` | *(DevTools, when enabled)* Copies test images into `incoming/` at a configured interval for pipeline testing |

---

### Offline and Network Loss Behavior (High Level)

The system is built to run on a customer vision computer that may intermittently lose internet access. When the network, S3, or the ImageDealer API are unavailable:

- **Images are still accepted and compressed**:
  - New images continue to flow through `incoming/` → `compressing/` → `compressed/`/`uploadable/` as long as auto-processing is enabled.
  - All work at this stage is local and does not depend on the cloud.
- **Uploads and product updates back off but do not lose work**:
  - Uploads from `uploadable/` use bounded retry policies. While offline, files simply accumulate in `uploadable/` and, if retries are exhausted, are moved to dedicated failure folders (e.g. `upload_failed/`, `upload_staging_failed/`) for investigation.
  - Product image updates are buffered to JSON files under the configured `BasePath` (e.g. `pending-product-updates.json`, `failed-product-updates.json`, `product-update-attempts.json`, `dead-letter-product-updates.json`; retry metadata: `compression-retries.json`, `upload-retries.json`) and retried with exponential backoff once connectivity returns. All JSON files use atomic writes and encoding fallback to guard against corruption from crashes or encoding mismatches (e.g. UTF-16).
- **Recovery after crash or reboot**:
  - On service startup, existing files in the image folders and the product update JSON files are reloaded and re-enqueued so that previously pending or failed work resumes automatically.

For a detailed description of the folders, JSON files, and services involved in offline behavior and recovery, see the **\"Offline and Network Loss Behavior\"** section in the [ImageDealer Service README](ImageDealer/README.md).

---

## Environments

The system operates against two cloud environments. The backend services (Keycloak, ImageDealer API, Hasura, S3) run on EC2 instances in AWS.

| Environment | Keycloak | ImageDealer API | Config File |
|-------------|----------|--------|-------------|
| **Preview** (testing) | `preview.auth.pi.trivision.io` | `preview.apiv2.pi.trivision.io` | `appsettings.Preview.json` |
| **Production** | `auth.pi.trivision.io` | `apiv2.pi.trivision.io` | `appsettings.Production.json` |

The ImageDealer service itself runs on the customer's vision computer (on-premise Windows machine), not in the cloud. It connects outbound to the appropriate cloud environment based on which configuration is active.

For local development, a third environment uses locally running containers (MinIO for S3, local Keycloak/Hasura/API) configured via `appsettings.Development.json`.

---

## Prerequisites

### For Building (all scenarios)

- **.NET 10.0 SDK** or later ([download](https://dotnet.microsoft.com/download/dotnet/10.0)) - verify: `dotnet --version`
- **Windows** 10/11 or Windows Server 2016+
- **IDE** (recommended): Visual Studio 2022/2026 (v17.13+) or VS Code with C# Dev Kit

### Additional for Local Development

- **Docker Desktop** - for running MinIO (local S3) and PI infrastructure containers
- **Access to the PI repository** - for the docker-compose setup that runs Keycloak, Hasura, and the API locally

### Additional for Production Deployment

- **Keycloak credentials** - valid username and password for the target environment (preview or production)
- **Network access** - the target machine must be able to reach the cloud endpoints

---

## Local Development

### 1. Clone the repository

```bash
git clone https://github.com/trivision-christian/ImageDealer.git
```

### 2. Configure Keycloak credentials

Create `keycloak_secrets.txt` at the repository root (ignored by git):

```
username: <keycloak username>
password: <keycloak password>
```

### 3. Start MinIO (local S3)

```powershell
docker run `
  -p 9000:9000 `
  -p 9001:9001 `
  --name minio `
  -e MINIO_ROOT_USER=minioadmin `
  -e MINIO_ROOT_PASSWORD=minioadmin `
  minio/minio server /data --console-address ":9001"
```

### 4. Start the PI infrastructure containers

From the **PI repository**, run the docker-compose setup to start Keycloak, Hasura, the API, and PostgreSQL locally:

```powershell
docker compose up
```

Wait until all containers are healthy before proceeding.

### 5. Open and build the solution

Open `ImageDealer.slnx` in Visual Studio and build (`Ctrl+Shift+B`).

### 6. Enable auto-feed for pipeline testing (optional)

To test the full pipeline without a real inspection program, enable auto-feed in `appsettings.Development.json`:

```json
"DevTools": {
  "AutoFeed": { "Enabled": true },
  "Benchmark": {
    "TestImagesPath": "C:\\TriVision\\ImageDealer\\Images\\incoming_saved",
    "TestIntervalSeconds": 0.5,
    "BatchSize": 3
  }
}
```

This copies images from `TestImagesPath` into `incoming/` at the configured interval. Alternatively, pass `--dev-auto-feed` when starting the app.

### 7. Configure startup projects

- Right-click the Solution in Solution Explorer
- Select **"Configure Startup Projects..."**
- Choose **"Multiple startup projects"**
- Set:
  1. `ImageDealer` - Start
  2. `ImageDealerUI` - Start

### 8. Run

Press `F5` to start debugging.

### 9. Verify

- Watch images get compressed and uploaded to MinIO
- Monitor status in the UI
- Access the MinIO console at http://localhost:9001 (credentials: `minioadmin` / `minioadmin`)
- View uploaded images in the `images` bucket

---

## Production Deployment

For deploying to a customer's vision computer. The cloud services (Keycloak, ImageDealer API, Hasura, S3) must already be running in the target environment (preview or production).

Detailed step-by-step instructions are in the project-specific READMEs:

- **Service**: [ImageDealer/README.md](https://github.com/trivision-christian/ImageDealer/blob/main/ImageDealer/README.md) - build, deploy, and manage the Windows Service
- **UI** (optional): [ImageDealerUI/README.md](https://github.com/trivision-christian/ImageDealer/blob/main/ImageDealerUI/README.md) - build and install the WPF monitoring application

### Quick Overview

1. **Publish** the service (and optionally the UI) with the correct environment configuration
2. **Copy** the publish output to the target machine (`C:\TriVision\ImageDealer\Service\`)
3. **Create** `keycloak_secrets.txt` with production credentials on the target machine
4. **Run** `deploy_script.ps1` as Administrator to install the .NET runtime, register, and start the Windows Service
5. **Verify** the service is running: `Get-Service ImageDealer`

### Environment Selection

The active environment is determined by the `DOTNET_ENVIRONMENT` environment variable on the target machine. The deployment script configures this automatically, but it can also be set manually:

| Environment Variable | Config File Used | Endpoints |
|---------------------|-----------------|-----------|
| `Preview` | `appsettings.Preview.json` | `preview.*.pi.trivision.io` |
| `Production` | `appsettings.Production.json` | `*.pi.trivision.io` |

---

## Configuration

Configuration is split across environment-specific files:

| File | Environment |
|------|-------------|
| `appsettings.json` | Base/shared defaults |
| `appsettings.Development.json` | Local development |
| `appsettings.Preview.json` | Preview/staging (cloud) |
| `appsettings.Production.json` | Production (cloud) |

### Key Configuration Sections

#### `ImageDealer`

| Setting | Description | Default |
|---------|-------------|---------|
| `BasePath` | Root path for image folders and JSON metadata | `C:\TriVision\ImageDealer\Images` |
| `IncomingFolder` | Folder for newly arrived images from the inspection program | `incoming` |
| `CompressingFolder` | Folder for images currently being compressed | `compressing` |
| `CompressedFolder` | Folder for intermediate compressed files (before upload) | `compressed` |
| `UploadableFolder` | Folder for compressed files ready to upload to S3 | `uploadable` |
| `CompressionFailedFolder` | Folder for images where compression failed and will be retried | `compression_failed` |
| `UploadFailedFolder` | Folder for images where S3 upload failed after retries | `upload_failed` |
| `UploadStagingFailedFolder` | Folder for failures during upload staging (falls back to `UploadFailedFolder` if empty) | `upload_staging_failed` |
| `CompressionQuality` | JPEG quality (0–100) | `70` |
| `TransparencyBackground` | RGB background for transparent images | `[255, 255, 255]` |
| `MaxConcurrentCompressions` | Maximum parallel compression operations | `2` |
| `MaxConcurrentUploads` | Maximum parallel upload operations | `10` |
| `UploadRetryDelayMs` | Delay between individual upload retry attempts (milliseconds) | `5000` |
| `MaxRetryAttempts` | Number of upload retry attempts before moving to failure folder | `3` |
| `CompressionBatchSize` | Number of files processed per compression batch | `6` |
| `UploadBatchSize` | Number of files processed per upload batch | `8` |
| `CompressionBatchDelayMs` | Optional delay between compression batches (milliseconds) | `0` |
| `NamedPipeName` | Named pipe name for UI IPC | `ImageDealerPipe` |
| `MetricsSampleIntervalSeconds` | System metrics sampling interval (used by DevTools benchmarks) | `10` |
| `ProductUpdateBatchSize` | S3 keys per product image update batch | `50` |
| `ProductUpdateFlushIntervalMs` | Max wait before flushing a partial product update batch (milliseconds) | `5000` |
| `ProductUpdateMaxRetries` | Max retry attempts per batch before persisting to failed JSON | `3` |
| `ProductUpdateRetryBaseDelayMs` | Base delay for product update exponential backoff (milliseconds) | `2000` |
| `ProductUpdateMaxLifetimeAttempts` | Max lifetime attempts per S3 key before moving to dead-letter JSON | `20` |
| `MaxConsecutiveFailuresBeforeEscalation` | Consecutive failure threshold before logging a critical error | `10` |
| `PendingProductUpdatesFileName` | JSON file name for pending product update keys | `pending-product-updates.json` |
| `FailedProductUpdatesFileName` | JSON file name for failed-but-retryable product update keys | `failed-product-updates.json` |
| `ProductUpdateAttemptsFileName` | JSON file name for tracking lifetime attempt counts per key | `product-update-attempts.json` |
| `DeadLetterProductUpdatesFileName` | JSON file name for dead-letter product update keys (retried after cooldown) | `dead-letter-product-updates.json` |
| `ProductUpdateDeadLetterCooldownSeconds` | Seconds before dead-letter keys are moved back for retry (Development: 10, Production: 3600) | `3600` |
| `CompressionRetryMetadataFileName` | JSON file name for compression retry attempt counts and timestamps (cooldown) | `compression-retries.json` |
| `CompressionRetryCooldownSeconds` | Seconds before compression-failed files are retried again after max attempts (Development: 10, Production: 3600) | `3600` |
| `UploadRetryMetadataFileName` | JSON file name for upload retry attempt counts and timestamps | `upload-retries.json` |
| `UploadRetryCooldownSeconds` | Seconds before upload-failed files are retried again after max attempts (Development: 10, Production: 3600) | `3600` |
| `UnhandledLogFileName` | File name for unhandled error log entries | `unhandled.log` |
| `NetworkHealthCheckIntervalSeconds` | Interval between network health checks (seconds) | `30` (preview/production), `10` (development) |
| `NetworkHealthFailureThreshold` | Number of consecutive failed checks before considering the network offline | `3` (preview/production), `1` (development) |
| `NetworkHealthRelativeEndpoint` | Relative endpoint used for network health checks | `/health` |

#### `DevTools`

| Setting | Description | Default |
|---------|-------------|---------|
| `DevTools:AutoFeed:Enabled` | Enable auto-feed (copies test images into `incoming/` for pipeline testing) | `false` |
| `DevTools:Benchmark:TestImagesPath` | Source folder for test images (auto-feed and benchmarks) | - |
| `DevTools:Benchmark:TestIntervalSeconds` | Interval between batches (seconds) | `0.5` |
| `DevTools:Benchmark:BatchSize` | Number of images per batch | `3` |
| `DevTools:Benchmark:BenchmarkBatches` | Default number of batches when running `--benchmark-* --batches` | `1` |

For benchmarks and performance logging, run `ImageDealer.exe --benchmark-compress`, `--benchmark-upload`, or `--benchmark-algorithm`. See [ImageDealer.DevTools/README.md](ImageDealer.DevTools/README.md).

#### `Keycloak`

| Setting | Description |
|---------|-------------|
| `BaseAddress` | Keycloak server URL (environment-dependent) |
| `AuthEndpoint` | OpenID Connect token endpoint |
| `ClientId` | Keycloak client ID |

#### `KeycloakSecretsFilePath` (root-level)

| Setting | Description | Default |
|---------|-------------|---------|
| `KeycloakSecretsFilePath` | Path to file containing `username:` and `password:` lines for Keycloak service account (relative to application directory) | `../keycloak_secrets.txt` |

#### `Api`

| Setting | Description |
|---------|-------------|
| `BaseAddress` | ImageDealer API base URL (environment-dependent) |
| `S3UrlEndpoint` | Endpoint for presigned S3 upload URLs |
| `ProductsEndpoint` | Endpoint for product image updates |

---

## Technical Challenges

- Stable offline operation and network interruption handling
- JSON file corruption resilience: encoding fallback (UTF-8, UTF-16), atomic writes, and automatic repair when metadata files are corrupted
- Controlled resource consumption to avoid impacting critical vision processes (process runs at `BelowNormal` priority)
- Managing limited local storage capacity
- Cost optimization for millions of images
- Reliable batched product updates with persistence of failed updates
- Automatic Keycloak token refresh and re-authentication on failure

---

## Storage Optimization

### S3 Storage Tiers

When storing millions of images, storage costs can be optimized using S3 Storage Tiers and lifecycle policies:

| Storage Class | Access Pattern | Price / GB / Month |
|--------------|----------------|-------------------|
| Standard | Frequent access | $0.023 |
| Standard-IA | Infrequent access | $0.0125 |
| Glacier Instant Retrieval | Rare, fast retrieval | $0.004-0.005 |
| Glacier Deep Archive | Long-term archive | $0.00099 |

**Lifecycle Strategy:**

- 0-30 days: Standard
- 30-90 days: Standard-IA
- 90-180 days: Glacier Instant Retrieval
- 180+ days: Glacier Deep Archive

**Example:**
1,000,000 images at 500 KB each (~500 GB) in Deep Archive costs approximately $0.50/month, representing a 95% savings compared to Standard storage.

### JPEG Recompression

Images can be recompressed from Q90+ to Q82-85 without visible quality loss, typically reducing file size by 20-35%.

**Process (using AWS Batch + EC2 Spot):**

1. List S3 objects
2. Download batch
3. Strip metadata (EXIF, ICC)
4. Recompress with libjpeg-turbo/mozjpeg
5. Upload back to S3
6. Delete temporary files

**Cost Estimate:**

- 1,000,000 images x 10 ms per image = ~2.8 CPU hours
- EC2 Spot (8 vCPU) runtime: ~20 minutes at $0.30-0.50
- S3 GET + PUT requests: ~$5-10
- **Total one-time cost: $10-15**

### Results

- Smaller file sizes reduce ongoing S3 costs
- Automated tiering minimizes administration overhead
- Low one-time recompression cost with break-even in a few months
- Combined recompression and lifecycle management provides approximately 95% cost savings
- Future consideration: JPEG XL for additional optimization if compatibility requirements allow

---
