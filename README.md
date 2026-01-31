# ImageDealer

ImageDealer is a small image-processing worker (background service) and a companion UI (tray/WPF) app that communicate over a local named pipe. The worker monitors folders, compresses images, and uploads them to S3. The UI shows status and can request manual or automatic sync.

This README explains the solution layout, how the IPC works (named pipes), configuration, how to run for development, and required changes / recommendations for production deployments.

---

## Repository layout

- `ImageDealer/` — Worker service project (background service). Key files:
  - `Program.cs` — worker host startup and registration of background services.
  - `Services/BackgroundServices/NamedPipeBackgroundService.cs` — named pipe server implementation.
  - `Models/ImageDealerOptions.cs` — configuration model (including named pipe name and optional auth token).

- `ImageDealerUI/` — WPF UI project (tray/window app). Key files:
  - `App.xaml.cs` — UI host startup using `Host.CreateDefaultBuilder`, DI and hosted services.
  - `MainWindow.xaml(.cs)` — UI and control handlers.
  - `Services/NamedPipeClientService.cs` — named pipe client, implemented as a hosted `BackgroundService` and exposed via `INamedPipeClient`.
  - `appsettings.json` — UI configuration (pipe name, timeouts, optional token).

- `S3UrlServer/` — Optional local Web API used to generate S3 presigned POST URLs for uploads. Useful in development when running a local S3-compatible server (MinIO).
  - `Program.cs` / `Controllers` — simple API to provide presigned upload URLs consumed by the worker.

---

## Architecture and IPC protocol

- IPC mechanism: Windows Named Pipes using `NamedPipeServerStream` (server) and `NamedPipeClientStream` (client).
- Transmission mode: `PipeTransmissionMode.Message` to preserve message boundaries.
- Connection model: single long-lived client connection used to send multiple newline-framed JSON commands. The server processes commands in a loop and replies with a newline-delimited JSON response.
- Handshake: client sends a JSON "Hello" object with `Version` and optional `Token`. Server validates token (if configured) and replies with a `Welcome` JSON. This helps detect mismatched versions and supports a simple application-layer auth token.
- Message format: simple JSON strings (UTF-8) sent as lines. Example command: `"status"` or JSON envelope (if extended later).

Files implementing the protocol:
- Server: `ImageDealer/Services/BackgroundServices/NamedPipeBackgroundService.cs`
- Client: `ImageDealerUI/Services/NamedPipeClientService.cs`

---

## Development: run locally

1. Build solution in Visual Studio or using `dotnet build` (target .NET 10).
2. (Optional) Start `S3UrlServer` if you plan to run a local S3-compatible server (MinIO) for development. From the `S3UrlServer` folder run:

```bash
cd S3UrlServer
dotnet run
```

3. Start the worker (ImageDealer) project. For quick dev run, start it from the IDE. The worker starts the `NamedPipeBackgroundService` and listens for connections.
4. Start the UI project (ImageDealerUI). It uses `Host.CreateDefaultBuilder` and registers `NamedPipeClientService` as a hosted service; the client attempts handshake and connects to the worker.

The default pipe name is `ImageDealerPipe` (`ImageDealerOptions.NamedPipeName`).

---

## Configuration

Shared settings (worker) are in `ImageDealer/Models/ImageDealerOptions.cs`.
UI settings are in `ImageDealerUI/appsettings.json`.

Important keys (section `ImageDealer`):

- `NamedPipeName` (string) — the pipe name used by both worker and UI. Default: `ImageDealerPipe`.
- `ConnectTimeoutMs` (int) — connection/read timeout (client).
- `MaxAttempts` (int) — client retry attempts (where applicable).
- `NamedPipeAuthToken` (string?) — optional shared token for app-layer authentication.
- `AllowedPipeUserSids` (string[]?) — optional list of SIDs or group names the server should grant access to (see production notes).

Edit `ImageDealerUI/appsettings.json` to change client-side values. For the worker, configure `ImageDealerOptions` (for production you will likely provide a configuration file or registry settings used by the service host).

---

## Security and production requirements (must-read)

The following items are required or strongly recommended before deploying the worker as a native Windows service and the UI as a native interactive app:

1. Pipe ACLs (required if the service runs under a different account):
   - Services commonly run under `LocalSystem` or a service account. Default named-pipe ACLs may prevent interactive users from connecting.
   - The server now applies explicit `PipeSecurity` by default granting `BUILTIN\\Users` ReadWrite and `BUILTIN\\Administrators` FullControl. For production, restrict ACLs to the minimal needed principals (specific SIDs or groups).
   - Configure allowed principals via `ImageDealerOptions.AllowedPipeUserSids` or ensure installer configures ACLs during installation.

2. Application-level auth (recommended):
   - You can set `NamedPipeAuthToken` on both worker and UI to a shared secret. The client will send it in the HELLO handshake and the server will validate it.
   - This is not a substitute for OS-level ACLs but adds an additional protection in case ACLs are misconfigured.

3. Service account and session considerations:
   - If you run the worker as a Windows Service in session 0, the UI runs in interactive sessions. Ensure the pipe is created with ACLs that allow cross-session access.
   - Evaluate whether to run the worker under a specific service account (least privilege) and grant the UI user rights accordingly.

4. Installer and privilege management (required):
   - Provide an installer (MSI / setup) that registers the worker as a Windows service, sets service account, and configures named-pipe ACLs (if needed).
   - The installer should also write the production `appsettings.json` files (or other configuration store) for both worker and UI with the correct `NamedPipeName` and optional auth token.

5. Logging and monitoring (required):
   - Ensure `ILogger` sinks send logs to a file, Windows Event Log, or centralized logging system in production.
   - Monitor connection failures (frequent reconnects), auth failures, and command latencies.

6. Hardening (recommended):
   - If you require stronger guarantees, implement per-client authentication (e.g., Windows authentication / impersonation), or switch to a TLS-enabled channel (e.g., local HTTPS + Kestrel or gRPC over loopback with certificates).

---

## Troubleshooting (common issues)

- `TimeoutException` on connect: typically a server not running, server busy, mismatched pipe name, or pipe ACL blocking clients. Check worker logs and ensure the pipe name matches and the worker is accepting connections.
- Authentication failures: ensure `NamedPipeAuthToken` matches on both sides (UI and worker), or leave empty if not used.
- Permission denied to set pipe ACLs: installer or service process may require elevated privileges to set `PipeSecurity`. If setting ACLs fails at runtime, server logs a warning and falls back to default ACLs (not recommended for production).

---

## Extensibility and future work

- Multiplexing: if you need concurrent UI requests without head-of-line blocking, implement request-ID framing in the protocol (server must echo request IDs).
- Protocol versioning: currently the HELLO/WELCOME exchange contains a `Version` field. Use it to gate protocol changes.
- Transport alternatives: consider gRPC over loopback if you expect richer APIs or cross-platform clients.

---

## Contributing

1. Fork the repository.
2. Create a feature branch, implement tests where applicable, and open a PR against `main`.

---

## License

See repository license (if any). If none, add one appropriate to your organization.
