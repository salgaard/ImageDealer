using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using ImageDealer.Models;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Services
{
    // Named pipe server implemented as background service
    public sealed class NamedPipeHostedService : BackgroundService
    {                   
        private readonly ImageDealerOptions _options;
        private readonly IFileProcessorService _fileProcessor;
        private readonly ILogger<NamedPipeHostedService> _logger;
        private readonly SemaphoreSlim _processingLock;
        private readonly ProcessingController _processingController;

        public NamedPipeHostedService(
            ImageDealerOptions options,
            IFileProcessorService fileProcessor,
            ILogger<NamedPipeHostedService> logger,
            SemaphoreSlim processingLock,
            ProcessingController processingController)
        {
            _options = options;
            _fileProcessor = fileProcessor;
            _logger = logger;
            _processingLock = processingLock;
            _processingController = processingController;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("NamedPipeHostedService starting, pipe name: {Pipe}", _options.NamedPipeName);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        _options.NamedPipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    _logger.LogDebug("Waiting for named pipe client...");
                    await server.WaitForConnectionAsync(stoppingToken);
                    _logger.LogDebug("Named pipe client connected");

                    await HandleClientAsync(server, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Named pipe server error");
                    try { await Task.Delay(1000, stoppingToken); } catch { }
                }
            }

            _logger.LogInformation("NamedPipeHostedService stopping");
        }

        private async Task HandleClientAsync(Stream stream, CancellationToken cancellationToken)
        {
            try
            {
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(stream, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };

                var commandLine = await reader.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(commandLine))
                {
                    return;
                }

                var responseJson = await ProcessCommandAsync(commandLine.Trim(), cancellationToken);
                await writer.WriteLineAsync(responseJson);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error handling named pipe client");
            }
        }

        private async Task<string> ProcessCommandAsync(string command, CancellationToken cancellationToken)
        {
            switch (command.ToLowerInvariant())
            {
                case "status":
                    return await GetStatusJsonAsync();
                case "start-auto":
                    _processingController.StartAuto();
                    return BuildSimpleResultJson(true, "Automatic sync started");
                case "stop-auto":
                    _processingController.StopAuto();
                    return BuildSimpleResultJson(true, "Automatic sync stopped");
                case "trigger-sync":
                    // kept for backward compatibility
                    return await TriggerSyncJsonAsync(cancellationToken);
                default:
                    return BuildSimpleResultJson(false, $"Unknown command: {command}");
            }
        }

        private Task<string> GetStatusJsonAsync()
        {
            var basePath = _options.BasePath;
            var incomingPath = Path.Combine(basePath, _options.IncomingFolder);
            var processingPath = Path.Combine(basePath, _options.ProcessingFolder);
            var compressedPath = Path.Combine(basePath, _options.CompressedFolder);
            var failedPath = Path.Combine(basePath, _options.FailedFolder);

            string[] imageExtensions = new[] { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif" };

            string[] GetFiles(string path)
            {
                if (!Directory.Exists(path)) return Array.Empty<string>();
                try
                {
                    return Directory.GetFiles(path)
                        .Where(f => imageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                        .Select(Path.GetFileName)
                        .OrderBy(n => n)
                        .ToArray();
                }
                catch
                {
                    return Array.Empty<string>();
                }
            }

            var incomingFiles = GetFiles(incomingPath);
            var processingFiles = GetFiles(processingPath);
            var compressedFiles = GetFiles(compressedPath);
            var failedFiles = GetFiles(failedPath);

            // Build JSON via Utf8JsonWriter to avoid reflection-based System.Text.Json serialization
            using var ms = new MemoryStream();
            using (var jsonWriter = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false }))
            {
                jsonWriter.WriteStartObject();
                jsonWriter.WriteString("Status", "running");
                jsonWriter.WriteBoolean("AutoEnabled", _processingController.IsAutoEnabled);

                jsonWriter.WritePropertyName("Folders");
                jsonWriter.WriteStartObject();

                void WriteFolder(string name, string[] files)
                {
                    jsonWriter.WritePropertyName(name);
                    jsonWriter.WriteStartObject();
                    jsonWriter.WritePropertyName("Files");
                    jsonWriter.WriteStartArray();
                    foreach (var f in files)
                        jsonWriter.WriteStringValue(f);
                    jsonWriter.WriteEndArray();
                    jsonWriter.WriteEndObject();
                }

                WriteFolder("Incoming", incomingFiles);
                WriteFolder("Processing", processingFiles);
                WriteFolder("Compressed", compressedFiles);
                WriteFolder("Failed", failedFiles);

                jsonWriter.WriteEndObject(); // Folders
                jsonWriter.WriteEndObject(); // root
                jsonWriter.Flush();
            }

            return Task.FromResult(Encoding.UTF8.GetString(ms.ToArray()));
        }

        private async Task<string> TriggerSyncJsonAsync(CancellationToken cancellationToken)
        {
            // Try to acquire processing lock. If busy, return busy response.
            var acquired = await _processingLock.WaitAsync(0, cancellationToken).ConfigureAwait(false);
            if (!acquired)
            {
                return BuildSimpleResultJson(false, "Worker is currently busy");
            }

            try
            {
                // Process batches until empty
                while (!cancellationToken.IsCancellationRequested)
                {
                    var batch = _fileProcessor.GetNextBatch(_options.BatchSize);
                    if (batch == null || !batch.Any()) break;

                    await _fileProcessor.ProcessBatchAsync(batch, cancellationToken).ConfigureAwait(false);
                }

                return BuildSimpleResultJson(true, "Sync completed (manual)");
            }
            catch (OperationCanceledException)
            {
                return BuildSimpleResultJson(false, "Operation canceled");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during manual trigger-sync");
                return BuildSimpleResultJson(false, ex.Message);
            }
            finally
            {
                _processingLock.Release();
            }
        }

        private static string BuildSimpleResultJson(bool success, string message)
        {
            using var ms = new MemoryStream();
            using (var jsonWriter = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false }))
            {
                jsonWriter.WriteStartObject();
                jsonWriter.WriteBoolean("Success", success);
                jsonWriter.WriteString("Message", message ?? string.Empty);
                jsonWriter.WriteEndObject();
                jsonWriter.Flush();
            }

            return Encoding.UTF8.GetString(ms.ToArray());
        }
    }
}
