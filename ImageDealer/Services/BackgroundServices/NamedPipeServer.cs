using ImageDealer.Logging;
using ImageDealer.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shared.Contracts.NamedPipe;
using Shared.Contracts.Responses;
using Shared.Serialization;
using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace ImageDealer.Services.BackgroundServices;

#pragma warning disable CA1416
public sealed class NamedPipeServer : BackgroundService
{
    private readonly ImageDealerConfiguration _options;
    private readonly ProcessingControllerService _processingController;
    private readonly ILogger<NamedPipeServer> _logger;
    private readonly StatusUpdateNotifier _statusNotifier;
    private readonly INetworkHealthService _networkHealth;
    private readonly FileLogger _defaultLogger;

    public NamedPipeServer(
        ImageDealerConfiguration options,
        ProcessingControllerService controller,
        ILogger<NamedPipeServer> logger,
        StatusUpdateNotifier statusNotifier,
        INetworkHealthService networkHealth,
        [FromKeyedServices("default")] FileLogger defaultLogger)
    {
        _options = options;
        _processingController = controller;
        _logger = logger;
        _statusNotifier = statusNotifier;
        _networkHealth = networkHealth;
        _defaultLogger = defaultLogger;
    }

    public override Task StartAsync(CancellationToken ct)
    {
        _logger.LogInformation("NamedPipeServer starting");
        return base.StartAsync(ct);
    }

    public override Task StopAsync(CancellationToken ct)
    {
        _logger.LogInformation("NamedPipeServer stopping");
        return base.StopAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int failures = 0;

        var pipeSecurity = new PipeSecurity();

        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));

        while (!stoppingToken.IsCancellationRequested)
        {
            using var pipe = NamedPipeServerStreamAcl.Create(
                    _options.NamedPipeName,
                    PipeDirection.InOut,
                    1, // maxNumberOfServerInstances
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    0, // default inBufferSize
                    0, // default outBufferSize
                    pipeSecurity);

            try
            {
                _logger.LogInformation("Waiting for client on pipe '{Name}'", _options.NamedPipeName);
                _defaultLogger.Log($"Waiting for client on pipe {_options.NamedPipeName}", "INFO");
                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                _logger.LogInformation("Client connected");
                _defaultLogger.Log("Client connected to pipe server", "INFO");

                failures = 0;

                await RunConnectionAsync(new StreamString(pipe), stoppingToken).ConfigureAwait(false);

                _logger.LogInformation("Client disconnected");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                failures++;
                _logger.LogWarning(ex, "Pipe server error (attempt {N}), reconnecting", failures);
                await Task.Delay(GetRetryDelay(failures), stoppingToken).ConfigureAwait(false);
            }
        }

        _logger.LogInformation("NamedPipeServer stopped");
    }

    private async Task RunConnectionAsync(StreamString ss, CancellationToken stoppingToken)
    {
        using var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        var outbound = Channel.CreateUnbounded<string>(
            new UnboundedChannelOptions { SingleReader = true });

        EventHandler<StatusUpdateEventArgs> onStatusUpdate = (_, _) =>
            outbound.Writer.TryWrite(JsonHelper.Serialize(PipeProtocol.Push(BuildStatusJson())));

        _statusNotifier.StatusUpdateRequested += onStatusUpdate;

        try
        {
            var requestTask = RunRequestLoopAsync(ss, outbound, connectionCts.Token);
            var writeTask = RunWriteLoopAsync(ss, outbound, connectionCts.Token);

            _ = requestTask.ContinueWith(_ => connectionCts.Cancel(), CancellationToken.None);
            _ = writeTask.ContinueWith(_ => connectionCts.Cancel(), CancellationToken.None);

            _statusNotifier.RequestStatusUpdateIfNeeded();

            await requestTask.ConfigureAwait(false);

            outbound.Writer.TryComplete();
            await writeTask.ConfigureAwait(false);
        }
        finally
        {
            connectionCts.Cancel();
            _statusNotifier.StatusUpdateRequested -= onStatusUpdate;
        }
    }

    private async Task RunRequestLoopAsync(StreamString ss, Channel<string> outbound, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var raw = await ss.ReadStringAsync(ct).ConfigureAwait(false);
                if (raw is null) break;

                var msg = JsonHelper.Deserialize<PipeMessage>(raw);
                if (msg is null || msg.Type != PipeMessageType.Request)
                {
                    _logger.LogWarning("Received unexpected frame from client, skipping");
                    continue;
                }

                _logger.LogInformation("Processing command '{Command}' (id={Id})", msg.Payload, msg.Id);

                var responsePayload = ProcessCommand(msg.Payload);
                var response = PipeProtocol.Response(msg.Id!, responsePayload);

                await outbound.Writer.WriteAsync(JsonHelper.Serialize(response), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "Request loop ended (client disconnected)");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Request loop exited unexpectedly");
        }
    }

    private async Task RunWriteLoopAsync(StreamString ss, Channel<string> outbound, CancellationToken ct)
    {
        try
        {
            await foreach (var frame in outbound.Reader.ReadAllAsync(ct))
                await ss.WriteStringAsync(frame, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "Write loop ended (client disconnected)");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Write loop exited unexpectedly");
        }
    }

    private string ProcessCommand(string command)
    {
        try
        {
            return command.ToLowerInvariant() switch
            {
                "status" => BuildStatusJson(),
                "start-auto" => StartAuto(),
                "stop-auto" => StopAuto(),
                _ => JsonHelper.Serialize(GenericResponse.Fail($"Unknown command: {command}"))
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing command '{Command}'", command);
            return JsonHelper.Serialize(GenericResponse.Fail(ex.Message));
        }
    }

    private string StartAuto()
    {
        _processingController.StartAuto();
        return BuildStatusJson();
    }

    private string StopAuto()
    {
        _processingController.StopAuto();
        return BuildStatusJson();
    }

    private string BuildStatusJson()
    {
        string[] extensions = { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif", ".jxl" };

        string[] GetFiles(string folder)
        {
            var path = Path.Combine(_options.BasePath, folder);
            if (!Directory.Exists(path)) return Array.Empty<string>();

            try
            {
                return Directory.GetFiles(path)
                    .Where(f => extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .Select(Path.GetFileName)
                    .OrderBy(n => n)
                    .ToArray()!;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error reading files from '{Folder}'", folder);
                return Array.Empty<string>();
            }
        }

        var compressionFailedFolder = string.IsNullOrWhiteSpace(_options.CompressionFailedFolder)
            ? _options.FailedFolder
            : _options.CompressionFailedFolder;
        var uploadFailedFolder = string.IsNullOrWhiteSpace(_options.UploadFailedFolder)
            ? _options.FailedFolder
            : _options.UploadFailedFolder;
        var uploadStagingFailedFolder = string.IsNullOrWhiteSpace(_options.UploadStagingFailedFolder)
            ? uploadFailedFolder
            : _options.UploadStagingFailedFolder;

        string[] pendingProductUpdateKeys = Array.Empty<string>();
        string[] failedProductUpdateKeys = Array.Empty<string>();
        string[] deadLetterProductUpdateKeys = Array.Empty<string>();

        string[] ReadProductUpdateKeys(string path)
        {
            const int maxAttempts = 3;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    if (!File.Exists(path))
                        return Array.Empty<string>();

                    var json = File.ReadAllText(path);
                    return JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.StringArray)
                           ?? Array.Empty<string>();
                }
                catch (IOException ex) when (attempt < maxAttempts)
                {
                    _logger.LogDebug(ex,
                        "Transient IO error reading product update keys from {Path} (attempt {Attempt})",
                        path, attempt);
                    Thread.Sleep(10 * attempt);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error reading product update keys from {Path}", path);
                    return Array.Empty<string>();
                }
            }

            return Array.Empty<string>();
        }

        var pendingUpdatesPath = Path.Combine(_options.BasePath, "pending-product-updates.json");
        pendingProductUpdateKeys = ReadProductUpdateKeys(pendingUpdatesPath);

        var failedUpdatesPath = Path.Combine(_options.BasePath, "failed-product-updates.json");
        failedProductUpdateKeys = ReadProductUpdateKeys(failedUpdatesPath);

        var deadLetterUpdatesPath = Path.Combine(_options.BasePath, "dead-letter-product-updates.json");
        deadLetterProductUpdateKeys = ReadProductUpdateKeys(deadLetterUpdatesPath);

        int compressionRetryFailures = 0;
        int uploadStagingRetryFailures = 0;
        int productUpdateFailures = 0;
        try
        {
            // Best-effort: if these services are registered, expose their consecutive failure counts.
            if (_processingController is { })
            {
                // These services are singletons, so resolving from the root service provider is safe here.
                var services = Program.HostServices;
                if (services != null)
                {
                    var compressionRetry = services.GetService<CompressionRetryBackgroundService>();
                    compressionRetryFailures = compressionRetry?.GetConsecutiveFailures() ?? 0;

                    var uploadStagingRetry = services.GetService<UploadStagingRetryBackgroundService>();
                    uploadStagingRetryFailures = uploadStagingRetry?.GetConsecutiveFailures() ?? 0;

                    var productUpdate = services.GetService<BatchedProductImageUpdateService>();
                    productUpdateFailures = productUpdate?.GetConsecutiveFailures() ?? 0;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to read consecutive failure counters for status");
        }

        var status = new StatusResponse
        {
            Status = _processingController.IsAutoEnabled ? "running: auto enabled" : "running: auto disabled",
            AutoEnabled = _processingController.IsAutoEnabled,
            Folders = new FolderGroup
            {
                Incoming = new FolderFiles { Files = GetFiles(_options.IncomingFolder) },
                Processing = new FolderFiles { Files = GetFiles(_options.ProcessingFolder) },
                Uploadable = new FolderFiles { Files = GetFiles(_options.UploadableFolder) },
                Failed = new FolderFiles { Files = GetFiles(_options.FailedFolder) },
                CompressionFailed = new FolderFiles { Files = GetFiles(compressionFailedFolder) },
                UploadFailed = new FolderFiles { Files = GetFiles(uploadFailedFolder) },
                UploadStagingFailed = new FolderFiles { Files = GetFiles(uploadStagingFailedFolder) }
            },
            NetworkOnline = _networkHealth.IsOnline,
            LastNetworkCheckUtc = _networkHealth.LastCheckUtc,
            PendingProductUpdateKeys = pendingProductUpdateKeys,
            FailedProductUpdateKeys = failedProductUpdateKeys,
            DeadLetterProductUpdateKeys = deadLetterProductUpdateKeys,
            CompressionRetryConsecutiveFailures = compressionRetryFailures,
            ProductUpdateConsecutiveFailures = productUpdateFailures,
            UploadStagingRetryConsecutiveFailures = uploadStagingRetryFailures
        };

        return JsonSerializer.Serialize(status, SharedJsonSerializerContext.Default.StatusResponse);
    }

    private static int GetRetryDelay(int failures) =>
        Math.Min(1000 * (1 << Math.Min(failures, 6)), 30_000);
}