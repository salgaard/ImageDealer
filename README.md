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

The solution (`ImageDealer.slnx`) contains three projects:

| Project | Type | Target | Description |
|---------|------|--------|-------------|
| **ImageDealer** | .NET Worker Service | `net10.0` | Core service: image compression, S3 upload, product updates, Keycloak auth |
| **ImageDealerUI** | WPF Application | `net10.0-windows` | Status monitoring and control UI communicating via named pipes |
| **Shared** | Class Library (NuGet) | `net10.0` | Shared contracts, serialization contexts, and pipe protocol types |

The **Shared** library is published as a NuGet package (`ImageDealer-Shared-Library`) via a GitHub Actions workflow.

---

## Architecture

### Processing Pipeline

```
incoming/ ──► processing/ ──► compressed/ ──► uploadable/ ──► S3 ──► Product API
   │              │                                │                    │
   │         (compression)                    (S3 upload)        (batch update)
   │                                               │
   └── failed/  ◄─────────────────────────────────┘
```

1. **ImageDealerBackgroundService** watches `incoming/` via `FileSystemWatcher` + polling, moves files to `processing/`, compresses them, and places results in `uploadable/`.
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
| System Metrics | PerformanceCounter + GC | CPU, memory, GC, and thread monitoring |
| Performance Logging | Custom FileLogger | Async queue-based, date-rotated log files for compression/upload/metrics |
| Shared Library | NuGet (GitHub Actions) | Shared contracts and serialization between service and UI |

### Directory Structure (Production)

```
C:\TriVision\ImageDealer\
├── Images\
│   ├── incoming/      # Raw images from inspection in any format
│   ├── processing/    # Images currently being compressed
│   ├── compressed/    # Finished compressed files (intermediate)
│   ├── uploadable/    # Files ready for S3 upload
│   └── failed/        # Images where compression or upload failed
├── Service\           # ImageDealer Windows Service
└── UI\                # ImageDealerUI WPF Application (optional)
```

### Background Services

| Service | Role |
|---------|------|
| `ImageDealerBackgroundService` | Watches `incoming/`, compresses batches into `uploadable/` |
| `ImageUploadBackgroundService` | Watches `uploadable/`, uploads to S3, enqueues product updates |
| `BatchedProductImageUpdateService` | Batches and sends product image updates to the API |
| `KeycloakTokenRefreshService` | Refreshes auth token at ~80% of lifetime |
| `SystemMetricsBackgroundService` | Periodically collects CPU, RAM, GC, and thread metrics |
| `NamedPipeServer` | IPC server for UI communication (status, start/stop auto) |
| `TestImagesBackgroundService` | *(Testing only)* Copies test images into `incoming/` at a configured interval |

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

### 6. Enable testing mode

In `appsettings.Development.json`, ensure testing is enabled:

```json
"Testing": {
  "Enabled": true
}
```

This copies images from `TestImagesPath` into `incoming/` at a configured interval so you don't need a real inspection program.

Set `"OnlyImageDealer": true` to skip Keycloak and API services (compression-only testing without the PI containers).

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
| `BasePath` | Root path for image folders | `C:\TriVision\ImageDealer\Images` |
| `CompressionQuality` | JPEG quality (0-100) | `70` |
| `TransparencyBackground` | RGB background for transparent images | `[255, 255, 255]` |
| `MaxConcurrentCompressions` | Parallel compression tasks | `2` |
| `MaxConcurrentUploads` | Parallel upload tasks | `10` |
| `CompressionBatchSize` | Files per compression batch | `6` |
| `UploadBatchSize` | Files per upload batch | `8` |
| `MaxRetryAttempts` | Upload retry attempts | `3` |
| `UploadRetryDelayMs` | Delay between upload retries | `5000` |
| `NamedPipeName` | Named pipe for UI communication | `ImageDealerPipe` |
| `ProductUpdateBatchSize` | S3 keys per product update batch | `50` |
| `ProductUpdateFlushIntervalMs` | Max wait before flushing product update batch | `5000` |
| `EnablePerformanceLogging` | Enable detailed performance log files | `false` |
| `MetricsSampleIntervalSeconds` | System metrics sampling interval | `10` |

#### `Testing`

| Setting | Description | Default |
|---------|-------------|---------|
| `Enabled` | Enable test mode (copies test images into incoming) | `false` |
| `OnlyImageDealer` | Skip Keycloak/API services (compression-only) | `false` |
| `TestImagesPath` | Source folder for test images | - |
| `TestIntervalSeconds` | Interval between test image injections | `0.5` |
| `BatchSize` | Number of test images per injection | `3` |

#### `Keycloak`

| Setting | Description |
|---------|-------------|
| `BaseAddress` | Keycloak server URL (environment-dependent) |
| `AuthEndpoint` | OpenID Connect token endpoint |
| `ClientId` | Keycloak client ID |

#### `Api`

| Setting | Description |
|---------|-------------|
| `BaseAddress` | ImageDealer API base URL (environment-dependent) |
| `S3UrlEndpoint` | Endpoint for presigned S3 upload URLs |
| `ProductsEndpoint` | Endpoint for product image updates |

---

## Technical Challenges

- Stable offline operation and network interruption handling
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
