using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using ImageDealer.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shared.Contracts.NamedPipe;
using Shared.Contracts.Responses;
using Shared.Serialization;

namespace ImageDealer.Services.BackgroundServices;

public sealed class NamedPipeServer : BackgroundService
{
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ImageDealerConfiguration _options;
    private readonly ProcessingControllerService _processingController;
    private readonly ILogger<NamedPipeServer> _logger;
    private readonly StatusUpdateNotifier _statusNotifier;

    public NamedPipeServer(
        ImageDealerConfiguration options,
        ProcessingControllerService controller,
        ILogger<NamedPipeServer> logger,
        IHostApplicationLifetime lifetime,
        StatusUpdateNotifier statusNotifier)
    {
        _options = options;
        _processingController = controller;
        _logger = logger;
        _lifetime = lifetime;
        _statusNotifier = statusNotifier;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("NamedPipeServer starting");
        int failures = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            var outbound = Channel.CreateUnbounded<string>(
                new UnboundedChannelOptions { SingleReader = true });

            using var pipe = new NamedPipeServerStream(
                _options.NamedPipeName,
                PipeDirection.InOut,
                maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            try
            {
                _logger.LogInformation("Waiting for client on pipe '{Name}'", _options.NamedPipeName);
                await pipe.WaitForConnectionAsync(stoppingToken);
                _logger.LogInformation("Client connected");
                failures = 0;

                var ss = new StreamString(pipe);

                EventHandler<StatusUpdateEventArgs> onStatusUpdate = (_, _) =>
                    outbound.Writer.TryWrite(JsonHelper.Serialize(PipeProtocol.Push(BuildStatusJson())));

                _statusNotifier.StatusUpdateRequested += onStatusUpdate;

                try
                {
                    var writeTask = RunWriteLoopAsync(ss, outbound, stoppingToken);

                    outbound.Writer.TryWrite(JsonHelper.Serialize(PipeProtocol.Push(BuildStatusJson())));

                    await RunRequestLoopAsync(ss, outbound, stoppingToken);

                    outbound.Writer.TryComplete();
                    await writeTask;
                }
                finally
                {
                    _statusNotifier.StatusUpdateRequested -= onStatusUpdate;
                }

                _logger.LogInformation("Client disconnected cleanly");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                failures++;
                _logger.LogWarning(ex, "Pipe server error (attempt {N})", failures);
                await Task.Delay(GetRetryDelay(failures), stoppingToken);
            }
        }

        _logger.LogInformation("NamedPipeServer stopped");
    }

    private async Task RunRequestLoopAsync(
        StreamString ss,
        Channel<string> outbound,
        CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var raw = await ss.ReadStringAsync(ct);
                if (raw is null) break;

                var msg = JsonHelper.Deserialize<PipeMessage>(raw);
                if (msg is null || msg.Type != PipeMessageType.Request)
                {
                    _logger.LogWarning("Received unexpected frame from client, skipping");
                    continue;
                }

                _logger.LogInformation("Processing command '{Command}' (id={Id})", msg.Payload, msg.Id);

                var responsePayload = await ProcessCommandAsync(msg.Payload, ct);

                var response = PipeProtocol.Response(msg.Id!, responsePayload);
                await outbound.Writer.WriteAsync(JsonHelper.Serialize(response), ct);
            }
        }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "Request loop ended (client likely disconnected)");
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunWriteLoopAsync(
        StreamString ss,
        Channel<string> outbound,
        CancellationToken ct)
    {
        try
        {
            await foreach (var frame in outbound.Reader.ReadAllAsync(ct))
                await ss.WriteStringAsync(frame, ct);
        }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "Write loop ended (client likely disconnected)");
        }
        catch (OperationCanceledException) { }
    }

    private async Task<string> ProcessCommandAsync(string command, CancellationToken ct)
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
        var basePath = _options.BasePath;
        string[] extensions = { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif", ".jxl" };

        string[] GetFiles(string folder)
        {
            var path = Path.Combine(basePath, folder);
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

        var status = new StatusResponse
        {
            Status = _processingController.IsAutoEnabled ? "running: auto enabled" : "running: auto disabled",
            AutoEnabled = _processingController.IsAutoEnabled,
            Folders = new FolderGroup
            {
                Incoming = new FolderFiles { Files = GetFiles(_options.IncomingFolder) },
                Processing = new FolderFiles { Files = GetFiles(_options.ProcessingFolder) },
                Compressed = new FolderFiles { Files = GetFiles(_options.CompressedFolder) },
                Failed = new FolderFiles { Files = GetFiles(_options.FailedFolder) }
            }
        };

        return JsonSerializer.Serialize(status, SharedJsonSerializerContext.Default.StatusResponse);
    }

    private static int GetRetryDelay(int failures) =>
        Math.Min(1000 * (1 << Math.Min(failures, 6)), 30_000);

    public override Task StartAsync(CancellationToken ct)
    {
        _logger.LogInformation("Named Pipe Server is starting");
        return base.StartAsync(ct);
    }

    public override Task StopAsync(CancellationToken ct)
    {
        _logger.LogInformation("Named Pipe Server is stopping");
        return base.StopAsync(ct);
    }
}