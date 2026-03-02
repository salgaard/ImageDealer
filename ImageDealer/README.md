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
- **Monitors** system metrics (CPU, RAM, GC, threads) and optionally writes performance logs
- **Communicates** with the optional ImageDealerUI via named pipes

---

## Environments

The service connects to cloud backend services that run on EC2 instances. Which endpoints are used depends on the active environment:

| Environment | Keycloak | ImageDealer API | Config File |
|-------------|----------|--------|-------------|
| **Preview** (testing) | `preview.auth.pi.trivision.io` | `preview.apiv2.pi.trivision.io` | `appsettings.Preview.json` |
| **Production** | `auth.pi.trivision.io` | `apiv2.pi.trivision.io` | `appsettings.Production.json` |
| **Development** | localhost (containers) | localhost (containers) | `appsettings.Development.json` |

The environment is selected via the `DOTNET_ENVIRONMENT` environment variable on the target machine.

---

## Build & Publish

1. **Verify configuration**: Check the appropriate `appsettings.{Environment}.json` for correct Keycloak and API URLs before publishing.

2. **Open a terminal** in the root solution directory.

3. **Publish**:
    ```powershell
    dotnet publish .\ImageDealer\ImageDealer.csproj -c Release
    ```

4. **Output location**:
    `...\ImageDealer\bin\Release\net10.0\publish\`

---

## Production Deployment

### Prerequisites

- The cloud services (Keycloak, ImageDealer API, Hasura, S3) must be running in the target environment
- The target machine needs internet access (for first-time .NET runtime install and ongoing S3 uploads)

### 1. Prepare Files on the Target Machine

* Copy the **contents** of the `publish` folder to: `C:\TriVision\ImageDealer\Service\`
* Copy **`deploy_script.ps1`** from the `scripts` folder to the target machine
* Create **`keycloak_secrets.txt`** in `C:\TriVision\ImageDealer\` with credentials for the target environment:

```
username: <keycloak username>
password: <keycloak password>
```

### 2. Verify Directory Structure

* **Service Executable**: `C:\TriVision\ImageDealer\Service\ImageDealer.exe`
* **Keycloak Secrets**: `C:\TriVision\ImageDealer\keycloak_secrets.txt`
* **Deployment Script**: Located anywhere accessible on the target machine

### 3. Run the Deployment Script

Open **PowerShell as Administrator** and execute:

```powershell
Set-ExecutionPolicy Bypass -Scope Process -Force
.\deploy_script.ps1
```

### What the Script Does

* **Pre-flight Check**: Validates that `C:\TriVision\ImageDealer\Service\ImageDealer.exe` exists
* **Runtime Install**: Downloads and installs the **.NET 10 Desktop Runtime** (if not already present)
* **Security**: Grants the Windows `SYSTEM` account Full Control over the Service folder
* **Service Registration**: Creates and starts the `ImageDealer` Windows Service

---

## Service Management

Use these commands in an Admin PowerShell:

| Action | Command |
|--------|---------|
| Check Status | `Get-Service ImageDealer` |
| Restart | `Restart-Service ImageDealer` |
| Stop | `Stop-Service ImageDealer` |
| Start | `sc.exe start ImageDealer` |
| Delete | `sc.exe delete ImageDealer` |
| Query | `sc.exe query ImageDealer` |

---

## Service Architecture

### Processing Pipeline

```
incoming/ ──► processing/ ──► uploadable/ ──► S3 ──► Product API
                  │                 │
             (compression)    (S3 upload + batch product update)
                  │
              failed/ ◄────────────┘
```

### Background Services

| Service | Responsibility |
|---------|---------------|
| `ImageDealerBackgroundService` | Watches `incoming/`, compresses images in batches, moves results to `uploadable/` |
| `ImageUploadBackgroundService` | Watches `uploadable/`, uploads to S3, enqueues product updates |
| `BatchedProductImageUpdateService` | Batches S3 keys, sends product updates to API, persists failures for retry |
| `KeycloakTokenRefreshService` | Refreshes Keycloak auth token at ~80% of lifetime |
| `SystemMetricsBackgroundService` | Collects CPU, RAM, GC, and thread metrics at a configurable interval |
| `NamedPipeServer` | IPC for UI clients: `status`, `start-auto`, `stop-auto` commands + push updates |

### Image Directories

```
C:\TriVision\ImageDealer\Images\
├── incoming/      # Raw images from inspection program
├── processing/    # Images currently being compressed
├── uploadable/    # Compressed images ready for S3 upload
└── failed/        # Images where compression or upload failed
```

### Logging

The service uses two logging mechanisms:

- **Standard `ILogger<T>`** via Microsoft.Extensions.Logging (console, event log)
- **Custom `FileLogger`** for performance logging (opt-in via `EnablePerformanceLogging`):
  - `logs/compression_*.log` - compression timings and results
  - `logs/upload_*.log` - upload timings and results
  - `logs/metrics_*.log` - system metrics snapshots
  - `logs/default_*.log` - general operational logs

  Log files are date-rotated and written asynchronously via a background queue.

---

## Configuration Reference

The service reads from `appsettings.json` with environment overrides (`appsettings.Production.json`, `appsettings.Preview.json`, etc.).

### `ImageDealer` Section

| Setting | Description | Default |
|---------|-------------|---------|
| `BasePath` | Root path for image folders | `C:\TriVision\ImageDealer\Images` |
| `CompressionQuality` | JPEG quality (0-100) | `70` |
| `TransparencyBackground` | RGB background for transparent images | `[255, 255, 255]` |
| `MaxConcurrentCompressions` | Parallel compression tasks | `2` |
| `MaxConcurrentUploads` | Parallel upload tasks | `10` |
| `CompressionBatchSize` | Files per compression batch | `6` |
| `UploadBatchSize` | Files per upload batch | `8` |
| `MaxRetryAttempts` | Upload retry count | `3` |
| `UploadRetryDelayMs` | Delay between retries (ms) | `5000` |
| `NamedPipeName` | Named pipe name for UI IPC | `ImageDealerPipe` |
| `ProductUpdateBatchSize` | S3 keys per product update batch | `50` |
| `ProductUpdateFlushIntervalMs` | Max wait before flushing update batch | `5000` |
| `ProductUpdateMaxRetries` | Product update retry count | `3` |
| `ProductUpdateRetryBaseDelayMs` | Base delay for exponential backoff (ms) | `2000` |
| `EnablePerformanceLogging` | Enable detailed file-based performance logs | `false` |
| `MetricsSampleIntervalSeconds` | System metrics sampling interval | `10` |

### `Keycloak` Section

| Setting | Description |
|---------|-------------|
| `BaseAddress` | Keycloak server URL (environment-dependent) |
| `AuthEndpoint` | OpenID Connect token endpoint |
| `ClientId` | Keycloak client ID |

### `Api` Section

| Setting | Description |
|---------|-------------|
| `BaseAddress` | ImageDealer API base URL (environment-dependent) |
| `S3UrlEndpoint` | Presigned S3 upload URL endpoint |
| `ProductsEndpoint` | Product image update endpoint |

---

## Optional: UI Deployment

*(Refer to [ImageDealerUI README.md](https://github.com/trivision-christian/ImageDealer/blob/main/ImageDealerUI/README.md) for instructions.)*

The **ImageDealerUI** is a separate, optional WPF application. If needed, publish it separately and place it in:
`C:\TriVision\ImageDealer\UI\`

*(The deployment script already installs the Desktop Runtime required for the UI to run.)*

---

## Recommended Directory Structure

```text
C:\TriVision\ImageDealer\
├── keycloak_secrets.txt
├── Service\              <-- ImageDealer Windows Service
├── UI\                   <-- ImageDealerUI (optional)
└── Images\
    ├── incoming\
    ├── processing\
    ├── uploadable\
    └── failed\
```
