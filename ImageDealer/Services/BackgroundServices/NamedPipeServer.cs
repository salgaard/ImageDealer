using ImageDealer.Models;
using Microsoft.Extensions.FileSystemGlobbing;
using Microsoft.Extensions.Logging;
using Shared;
using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using static NetVips.Enums;

namespace ImageDealer.Services.BackgroundServices
{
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
            int failures = 0;

            while (!stoppingToken.IsCancellationRequested)
            {
                var commandQueue = Channel.CreateUnbounded<string>();
                var outbound = Channel.CreateUnbounded<string>(
                    new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

                using var pipe = new NamedPipeServerStream(
                    _options.NamedPipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                try
                {
                    _logger.LogInformation("Waiting for client connection on pipe: {PipeName}", _options.NamedPipeName);
                    await pipe.WaitForConnectionAsync(stoppingToken);
                    _logger.LogInformation("Client connected");

                    failures = 0;
                    var ss = new StreamString(pipe);

                    EventHandler<StatusUpdateEventArgs> statusHandler = async (_, _) =>
                    {
                        try
                        {
                            await outbound.Writer.WriteAsync(
                                PipeProtocol.Push(GetStatusJson()),
                                stoppingToken);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Failed to push status update to client");
                        }
                    };

                    _statusNotifier.StatusUpdateRequested += statusHandler;

                    try
                    {
                        var readTask = RunReadLoopAsync(ss, commandQueue, stoppingToken);
                        var writeTask = RunWriteLoopAsync(ss, outbound, stoppingToken);

                        // Send initial status
                        await outbound.Writer.WriteAsync(PipeProtocol.Push(GetStatusJson()), stoppingToken);

                        // Process commands
                        await foreach (var command in commandQueue.Reader.ReadAllAsync(stoppingToken))
                        {
                            _logger.LogInformation("Processing command: {Command}", command);

                            var responsePayload = await ProcessCommandAsync(command, stoppingToken);
                            if (responsePayload != null)
                                await outbound.Writer.WriteAsync(responsePayload, stoppingToken);
                        }

                        outbound.Writer.TryComplete();
                        await Task.WhenAll(readTask, writeTask);
                    }
                    finally
                    {
                        // Always unsubscribe when client disconnects
                        _statusNotifier.StatusUpdateRequested -= statusHandler;
                    }

                    _logger.LogInformation("Client disconnected");
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    failures++;
                    _logger.LogWarning(ex, "Pipe server error (attempt {Failures}), reconnecting...", failures);
                    await Task.Delay(GetRetryDelay(failures), stoppingToken);
                }
            }

            _logger.LogInformation("NamedPipeServer stopped");
        }

        private static int GetRetryDelay(int failures) =>
            Math.Min(1000 * (1 << Math.Min(failures, 6)), 30000);

        private async Task RunReadLoopAsync(StreamString ss, Channel<string> commandQueue, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var cmd = await ss.ReadStringAsync(ct);
                    if (string.IsNullOrWhiteSpace(cmd)) break;
                    await commandQueue.Writer.WriteAsync(cmd, ct);
                }
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Read loop ended (client likely disconnected)");
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown
            }
            finally
            {
                commandQueue.Writer.TryComplete();
            }
        }

        private async Task RunWriteLoopAsync(StreamString ss, Channel<string> outbound, CancellationToken ct)
        {
            try
            {
                await foreach (var msg in outbound.Reader.ReadAllAsync(ct))
                    await ss.WriteStringAsync(msg, ct);
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Write loop ended (client likely disconnected)");
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown
            }
        }

        private async Task<string?> ProcessCommandAsync(string command, CancellationToken ct)
        {
            try
            {
                switch (command.ToLowerInvariant())
                {
                    case "status":
                        return GetStatusJson();

                    case "start-auto":
                        _processingController.StartAuto();
                        return GetStatusJson();

                    case "stop-auto":
                        _processingController.StopAuto();
                        return GetStatusJson();

                    default:
                        return JsonSerializer.Serialize(
                            new { Success = false, Message = $"Unknown command: {command}" },
                            JsonSerializationOptions.Default);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing command: {Command}", command);
                return JsonSerializer.Serialize(
                    new { Success = false, Message = ex.Message },
                    JsonSerializationOptions.Default);
            }
        }

        private string GetStatusJson()
        {
            var basePath = _options.BasePath;
            string[] imageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif", ".jxl" };

            string[] GetFiles(string folder)
            {
                var path = Path.Combine(basePath, folder);
                if (!Directory.Exists(path)) return Array.Empty<string>();
                try
                {
                    return Directory.GetFiles(path)
                        .Where(f => imageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                        .Select(Path.GetFileName)
                        .OrderBy(n => n)
                        .ToArray()!;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error reading files from folder: {Folder}", folder);
                    return Array.Empty<string>();
                }
            }

            var status = new
            {
                Status = _processingController.IsAutoEnabled
                    ? "running: auto enabled"
                    : "running: auto disabled",
                AutoEnabled = _processingController.IsAutoEnabled,
                Folders = new
                {
                    Incoming = new { Files = GetFiles(_options.IncomingFolder) },
                    Processing = new { Files = GetFiles(_options.ProcessingFolder) },
                    Compressed = new { Files = GetFiles(_options.CompressedFolder) },
                    Failed = new { Files = GetFiles(_options.FailedFolder) }
                }
            };

            return JsonSerializer.Serialize(status, JsonSerializationOptions.Default);
        }

        public override Task StartAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Named Pipe Server is starting");
            return base.StartAsync(cancellationToken);
        }

        public override Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Named Pipe Server is stopping");
            return base.StopAsync(cancellationToken);
        }
    }
}