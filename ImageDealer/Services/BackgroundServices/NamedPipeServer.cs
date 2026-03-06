using ImageDealer.Models;
using ImageDealer.Services;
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

/// <summary>
/// Listens for UI clients on a named pipe, handles status/start-auto/stop-auto
/// commands, and pushes live status (folders, network, retry counters) to connected clients.
/// </summary>
#pragma warning disable CA1416
public sealed class NamedPipeServer : BackgroundService
{
    private readonly ILogger<NamedPipeServer> _logger;
    private readonly IProcessingController _processingController;
    private readonly IStatusUpdateNotifier _statusNotifier;
    private readonly IStatusBuilder _statusBuilder;
    private readonly ImageDealerConfiguration _options;

    /// <summary>Creates the named pipe server with configuration and dependencies.</summary>
    public NamedPipeServer(
        ImageDealerConfiguration options,
        IProcessingController processingController,
        ILogger<NamedPipeServer> logger,
        IStatusUpdateNotifier statusNotifier,
        IStatusBuilder statusBuilder)
    {
        _options = options;
        _processingController = processingController;
        _logger = logger;
        _statusNotifier = statusNotifier;
        _statusBuilder = statusBuilder;
    }

    /// <summary>
    /// Logs the start and delegates to base.
    /// </summary>
    public override Task StartAsync(CancellationToken ct)
    {
        _logger.LogInformation("NamedPipeServer starting");
        return base.StartAsync(ct);
    }

    /// <summary>
    /// Logs the stop and delegates to base.
    /// </summary>
    public override Task StopAsync(CancellationToken ct)
    {
        _logger.LogInformation("NamedPipeServer stopping");
        return base.StopAsync(ct);
    }

    /// <summary>Accepts connections from UI clients, handles commands, and pushes status updates.</summary>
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
                pipeName: _options.NamedPipeName,
                direction: PipeDirection.InOut,
                maxNumberOfServerInstances: 1,
                transmissionMode: PipeTransmissionMode.Byte,
                options: PipeOptions.Asynchronous,
                inBufferSize: 0,
                outBufferSize: 0,
                pipeSecurity: pipeSecurity);

            try
            {
                _logger.LogInformation("Waiting for client on pipe '{Name}'", _options.NamedPipeName);
                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                _logger.LogInformation("Client connected");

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

    /// <summary>
    /// Handles a connected client: subscribes to status updates, runs request and write loops in parallel.
    /// </summary>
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

    /// <summary>
    /// Reads request frames from the client, processes commands, and writes responses to the outbound channel.
    /// </summary>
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

    /// <summary>
    /// Writes outbound frames (status pushes and command responses) to the client.
    /// </summary>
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

    /// <summary>
    /// Dispatches a command (status, start-auto, stop-auto) and returns the JSON response payload.
    /// </summary>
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

    /// <summary>
    /// Enables auto-processing and returns the updated status JSON.
    /// </summary>
    private string StartAuto()
    {
        _processingController.StartAuto();
        return BuildStatusJson();
    }

    /// <summary>
    /// Disables auto-processing and returns the updated status JSON.
    /// </summary>
    private string StopAuto()
    {
        _processingController.StopAuto();
        return BuildStatusJson();
    }

    /// <summary>
    /// Builds the full status JSON (folders, network, retry counters, product update keys).
    /// </summary>
    private string BuildStatusJson() =>
        JsonSerializer.Serialize(_statusBuilder.Build(), SharedJsonSerializerContext.Default.StatusResponse);

    /// <summary>
    /// Returns an exponential backoff delay in ms for pipe reconnection attempts.
    /// </summary>
    private static int GetRetryDelay(int failures) =>
        Math.Min(1000 * (1 << Math.Min(failures, 6)), 30_000);
}