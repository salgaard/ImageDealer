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
                    await PushStatusAsync(ss, stoppingToken);

                    await foreach (var commandRaw in _commandQueue.Reader.ReadAllAsync(stoppingToken))
                    {
                        _logger.LogInformation("Command: {Command}", commandRaw);

                        var command = new CommandMessage(commandRaw);
                        var response = await ProcessCommandAsync(command);
                        await _outbound.Writer.WriteAsync(PipeProtocol.Serialize(response), stoppingToken);

                        if (command.Command.Equals("start-auto", StringComparison.OrdinalIgnoreCase) ||
                            command.Command.Equals("stop-auto", StringComparison.OrdinalIgnoreCase))
                        {
                            await PushStatusAsync(ss, stoppingToken);
                        }
                    }

                    await Task.WhenAll(readTask, writeTask);
                    _outbound.Writer.TryComplete();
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
                string payload = PipeProtocol.Serialize(new PushMessage(GetStatusJson()));

                await _outbound.Writer.WriteAsync(payload, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to push status update");
            }
        }

        private static int GetRetryDelay(int failures) =>
            Math.Min(1000 * (1 << Math.Min(failures, 6)), 30000); // exponential backoff

        private async Task RunReadLoopAsync(StreamString ss, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested && ss != null)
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

        private async Task PushStatusAsync(StreamString ss, CancellationToken ct)
        {
            string payload = PipeProtocol.Serialize(new PushMessage(GetStatusJson()));
            await _outbound.Writer.WriteAsync(payload, ct);
        }

        private Task<ResponseMessage> ProcessCommandAsync(CommandMessage command)
        {
            try
            {
                return command.Command.ToLowerInvariant() switch
                {
                    "status" => Task.FromResult(new ResponseMessage(GetStatusJson())),
                    "start-auto" => StartAuto(),
                    "stop-auto" => StopAuto(),
                    _ => Task.FromResult(new ResponseMessage(
                        JsonSerializer.Serialize(new { Success = false, Message = $"Unknown command: {command.Command}" },
                        JsonSerializationOptions.Default)))
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Command error: {Command}", command.Command);
                return Task.FromResult(new ResponseMessage(
                    JsonSerializer.Serialize(new { Success = false, Message = ex.Message }, JsonSerializationOptions.Default)));
            }
        }

        private Task<ResponseMessage> StartAuto()
        {
            _processingController.StartAuto();
            var msg = JsonSerializer.Serialize(new { Success = true, Message = "Auto processing started" }, JsonSerializationOptions.Default);
            return Task.FromResult(new ResponseMessage(msg));
        }

        private Task<ResponseMessage> StopAuto()
        {
            _processingController.StopAuto();
            var msg = JsonSerializer.Serialize(new { Success = true, Message = "Auto processing stopped" }, JsonSerializationOptions.Default);
            return Task.FromResult(new ResponseMessage(msg));
        }

        private string GetStatusJson()
        {
            var basePath = _options.BasePath;
            string[] imageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif" };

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
