using ImageDealer.Models;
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

namespace ImageDealer.Services.BackgroundServices
{
    public sealed class NamedPipeServer : BackgroundService
    {
        private readonly ImageDealerOptions _options;
        private readonly ProcessingControllerService _processingController;
        private readonly ILogger<NamedPipeServer> _logger;
        private readonly Channel<string> _commandQueue = Channel.CreateUnbounded<string>();
        private readonly Channel<string> _outbound =
            Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        public NamedPipeServer(ImageDealerOptions options, ProcessingControllerService controller, ILogger<NamedPipeServer> logger)
        {
            _options = options;
            _processingController = controller;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            int failures = 0;

            while (!stoppingToken.IsCancellationRequested)
            {
                using var pipe = new NamedPipeServerStream(
                    _options.NamedPipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                try
                {
                    _logger.LogInformation("Waiting for client…");
                    await pipe.WaitForConnectionAsync(stoppingToken);
                    _logger.LogInformation("Client connected");

                    failures = 0;
                    var ss = new StreamString(pipe);

                    var readTask = RunReadLoopAsync(ss, stoppingToken);
                    var writeTask = RunWriteLoopAsync(ss, stoppingToken);

                    await PushStatusAsync(stoppingToken);

                    await foreach (var command in _commandQueue.Reader.ReadAllAsync(stoppingToken))
                    {
                        _logger.LogInformation("Command: {Command}", command);

                        var responsePayload = await ProcessCommandAsync(command, stoppingToken);
                        if (responsePayload != null)
                            await _outbound.Writer.WriteAsync(responsePayload, stoppingToken);
                    }

                    _outbound.Writer.TryComplete();
                    await Task.WhenAll(readTask, writeTask);
                    _logger.LogInformation("Client disconnected");
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    failures++;
                    _logger.LogWarning(ex, "Pipe server error, reconnecting...");
                    await Task.Delay(GetRetryDelay(failures), stoppingToken);
                }
            }

            _logger.LogInformation("NamedPipeServer stopped");
        }

        public async Task PushStatusUpdateAsync(CancellationToken ct)
        {
            try
            {
                await _outbound.Writer.WriteAsync(PipeProtocol.Push(GetStatusJson()), ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to push status update");
            }
        }

        private static int GetRetryDelay(int failures) =>
            Math.Min(1000 * (1 << Math.Min(failures, 6)), 30000);

        private async Task RunReadLoopAsync(StreamString ss, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var cmd = await ss.ReadStringAsync(ct);
                    if (string.IsNullOrWhiteSpace(cmd)) break;
                    await _commandQueue.Writer.WriteAsync(cmd, ct);
                }
            }
            catch (IOException) { }
            finally { _commandQueue.Writer.TryComplete(); }
        }

        private async Task RunWriteLoopAsync(StreamString ss, CancellationToken ct)
        {
            try
            {
                await foreach (var msg in _outbound.Reader.ReadAllAsync(ct))
                    await ss.WriteStringAsync(msg, ct);
            }
            catch (IOException) { }
        }

        private async Task PushStatusAsync(CancellationToken ct)
        {
            await _outbound.Writer.WriteAsync(PipeProtocol.Push(GetStatusJson()), ct);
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
                        await PushStatusAsync(ct);
                        return null;

                    case "stop-auto":
                        _processingController.StopAuto();
                        await PushStatusAsync(ct);
                        return null;

                    default:
                        return JsonSerializer.Serialize(
                            new { Success = false, Message = $"Unknown command: {command}" },
                            JsonSerializationOptions.Default);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Command error: {Command}", command);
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
                catch { return Array.Empty<string>(); }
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
    }
}