using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ImageDealer.Models;
using ImageDealer.Helpers;

namespace ImageDealer.Services.BackgroundServices
{
    public sealed class NamedPipeServer : BackgroundService
    {
        private readonly ImageDealerOptions _options;
        private readonly ILogger<NamedPipeServer> _logger;
        private readonly ProcessingControllerService _processingController;

        public NamedPipeServer(
            ImageDealerOptions options,
            IFileProcessorService fileProcessor,
            ILogger<NamedPipeServer> logger,
            SemaphoreSlim processingLock,
            ProcessingControllerService processingController)
        {
            _options = options;
            _logger = logger;
            _processingController = processingController;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Named Pipe Server starting: {PipeName}", _options.NamedPipeName);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunServerInstanceAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Server error, restarting...");
                    await Task.Delay(1000, stoppingToken);
                }
            }

            _logger.LogInformation("Named Pipe Server stopped");
        }

        private async Task RunServerInstanceAsync(CancellationToken stoppingToken)
        {
            using var pipeServer = new NamedPipeServerStream(
                pipeName: _options.NamedPipeName,
                direction: PipeDirection.InOut,
                maxNumberOfServerInstances: 1);

            _logger.LogInformation("Waiting for client...");

            await pipeServer.WaitForConnectionAsync(stoppingToken);

            _logger.LogInformation("Client connected!");

            try
            {
                var ss = new StreamString(pipeServer);

                while (!stoppingToken.IsCancellationRequested && pipeServer.IsConnected)
                {
                    string? line = await ss.ReadStringAsync(stoppingToken);

                    if (string.IsNullOrEmpty(line))
                    {
                        _logger.LogInformation("Client disconnected");
                        break;
                    }

                    _logger.LogInformation("Command: {Command}", line);

                    string response = await ProcessCommandAsync(line, stoppingToken);
                    await ss.WriteStringAsync(response, stoppingToken);

                    _logger.LogDebug("Response sent");
                }
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Client disconnected (IO error)");
            }
        }

        private async Task<string> ProcessCommandAsync(string command, CancellationToken cancellationToken)
        {
            try
            {
                switch (command.ToLowerInvariant())
                {
                    case "status":
                        return GetStatusJson();

                    case "start-auto":
                        _processingController.StartAuto();
                        return JsonSerializer.Serialize(new { Success = true, Message = "Auto processing started" }, JsonSerializationOptions.Default);

                    case "stop-auto":
                        _processingController.StopAuto();
                        return JsonSerializer.Serialize(new { Success = true, Message = "Auto processing stopped" }, JsonSerializationOptions.Default);

                    default:
                        return JsonSerializer.Serialize(new { Success = false, Message = $"Unknown command: {command}" }, JsonSerializationOptions.Default);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing command: {Command}", command);
                return JsonSerializer.Serialize(new { Success = false, Message = ex.Message }, JsonSerializationOptions.Default);
            }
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
                catch
                {
                    return Array.Empty<string>();
                }
            }

            var status = new
            {
                Status = _processingController.IsAutoEnabled ? "running: auto enabled" : "running: auto disabled",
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