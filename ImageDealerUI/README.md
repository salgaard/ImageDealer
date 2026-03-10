# ImageDealer UI (WPF)

The graphical user interface for the **ImageDealer** system. Connects to the local ImageDealer Windows Service via named pipes to provide real-time status monitoring and processing control.

The UI runs on the same machine as the ImageDealer service -- whether that's a local development machine or a production vision computer.

---

## Features

- **Real-time Monitoring**: Live view of image folders (`Incoming`, `Compressing`, `Uploadable`, `Failed (compression)`, `Failed (upload)`, `Failed (upload staging)`) and related product update status (pending/failed/dead-letter keys, network status)
- **Auto-processing Control**: Start and stop automatic image processing via dedicated buttons
- **Push Updates**: Receives live status pushes from the service without polling
- **Manual Refresh**: On-demand status fetch
- **Automatic Reconnection**: Reconnects to the service with exponential backoff (up to 30s) if the connection drops

---

## Build & Publish

1. **Open a terminal** in the root solution directory.

2. **Publish**:
    ```powershell
    dotnet publish .\ImageDealerUI\ImageDealerUI.csproj -c Release
    ```

3. **Output location**:
    `...\ImageDealerUI\bin\Release\net10.0-windows\publish\`

---

## Production Installation

### 1. Copy Files
Copy the contents of the UI `publish` folder to:
`C:\TriVision\ImageDealer\UI\`

### 2. Dependencies
* **.NET 10 Desktop Runtime** must be installed.
    * *If you have already run the `deploy_script.ps1` for the Service, the runtime is already installed. See the [Service README.md](https://github.com/trivision-christian/ImageDealer/blob/main/ImageDealer/README.md).*

### 3. Prerequisites
* The **ImageDealer Service** must be running and listening on the configured named pipe (default: `ImageDealerPipe`).

---

## How to Run

The UI is a standard desktop application (not a Windows Service).

1. Navigate to `C:\TriVision\ImageDealer\UI\`
2. Double-click **`ImageDealerUI.exe`**
3. **Optional**: Right-click `ImageDealerUI.exe` -> *Send to* -> *Desktop (create shortcut)* for easier access

---

## UI Layout

| Area | Description |
|------|-------------|
| **Top Bar** | Refresh, Start Auto, Stop Auto buttons + status text |
| **Incoming** | Files waiting to be processed (mapped from the service `IncomingFolder`) |
| **Compressing** | Files currently being compressed (mapped from `CompressingFolder`) |
| **Uploadable** | Compressed files ready for S3 upload (mapped from `UploadableFolder`) |
| **Failed (compression)** | Files in the service `CompressionFailedFolder` that are eligible for retry |
| **Failed (upload)** | Files in the service `UploadFailedFolder` where S3 upload failed after retries |
| **Failed (upload staging)** | Files in the service `UploadStagingFailedFolder` when configured, otherwise `UploadFailedFolder` |
| **Product Update / JSON Data** | Counts and key lists for pending/failed/dead-letter product updates plus network status, derived from `pending-product-updates.json`, `failed-product-updates.json`, `dead-letter-product-updates.json`, etc. |

The Start/Stop Auto buttons toggle based on the current `AutoEnabled` state reported by the service.

---

## Architecture

### Communication

The UI communicates with the ImageDealer service over **named pipes** using a JSON-based protocol:

| Message Type | Direction | Description |
|-------------|-----------|-------------|
| **Request** | UI -> Service | Commands: `status`, `start-auto`, `stop-auto` |
| **Response** | Service -> UI | Reply to a specific request |
| **Push** | Service -> UI | Unsolicited live status updates |

Messages use the `PipeMessage` format from the shared library with `Id`, `Type`, and `Payload` fields, transported via length-prefixed strings over `NamedPipeClientStream`.

### Dependencies

| Package | Purpose |
|---------|---------|
| `ImageDealer-Shared-Library` | Shared contracts (`StatusResponse`, `PipeMessage`, `PipeProtocol`, serialization) |
| `Microsoft.Extensions.Hosting` | Host builder, DI, configuration, logging |
| `Microsoft.Extensions.Logging` | Logging infrastructure |

---

## Configuration

The UI reads from `appsettings.json` (bundled with the application):

### `NamedPipeOptions`

| Setting | Description | Default |
|---------|-------------|---------|
| `Name` | Named pipe name (must match the service's `NamedPipeName`) | `ImageDealerPipe` |
| `ConnectTimeoutMs` | Connection timeout in milliseconds | `2000` |
| `NamedPipeAuthToken` | Optional authentication token | *(empty)* |
| `UsePersistentConnection` | Keep the pipe connection alive | `true` |

---

## Recommended Directory Structure

```text
C:\TriVision\ImageDealer\
├── Service\          <-- ImageDealer Windows Service
└── UI\               <-- This Application
```
