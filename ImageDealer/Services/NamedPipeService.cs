//using System.IO.Pipes;
//using System.Text.Json;
//using ImageDealer.Models;

//namespace ImageDealer.Services
//{
//    public interface INamedPipeService
//    {
//        Task StartAsync(CancellationToken cancellationToken);
//    }

//    public sealed class NamedPipeService : INamedPipeService
//    {
//        private readonly ImageDealerOptions _options;
//        private readonly IFileProcessorService _fileProcessor;
//        private readonly ILogger<NamedPipeService> _logger;

//        public NamedPipeService(
//            ImageDealerOptions options,
//            IFileProcessorService fileProcessor,
//            ILogger<NamedPipeService> logger)
//        {
//            _options = options;
//            _fileProcessor = fileProcessor;
//            _logger = logger;
//        }

//        public async Task StartAsync(CancellationToken cancellationToken)
//        {
//            while (!cancellationToken.IsCancellationRequested)
//            {
//                try
//                {
//                    using var pipeServer = new NamedPipeServerStream(
//                        _options.NamedPipeName,
//                        PipeDirection.InOut,
//                        NamedPipeServerStream.MaxAllowedServerInstances,
//                        PipeTransmissionMode.Byte,
//                        PipeOptions.Asynchronous);

//                    _logger.LogDebug("Waiting for client connection on pipe {PipeName}", _options.NamedPipeName);
//                    await pipeServer.WaitForConnectionAsync(cancellationToken);
//                    _logger.LogDebug("Client connected to pipe");

//                    await HandleClientAsync(pipeServer, cancellationToken);
//                }
//                catch (OperationCanceledException)
//                {
//                    break;
//                }
//                catch (Exception ex)
//                {
//                    _logger.LogError(ex, "Error in named pipe server");
//                    await Task.Delay(1000, cancellationToken);
//                }
//            }
//        }

//        private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
//        {
//            try
//            {
//                using var reader = new StreamReader(pipe);
//                using var writer = new StreamWriter(pipe) { AutoFlush = true };

//                var command = await reader.ReadLineAsync();
//                if (string.IsNullOrWhiteSpace(command))
//                {
//                    return;
//                }

//                var response = await ProcessCommandAsync(command, cancellationToken);
//                await writer.WriteLineAsync(JsonSerializer.Serialize(response));
//            }
//            catch (Exception ex)
//            {
//                _logger.LogError(ex, "Error handling pipe client");
//            }
//        }

//        private async Task<object> ProcessCommandAsync(string command, CancellationToken cancellationToken)
//        {
//            return command.ToLowerInvariant() switch
//            {
//                "status" => await GetStatusAsync(),
//                "trigger-sync" => await TriggerSyncAsync(cancellationToken),
//                "pause" => new { Success = false, Message = "Pause not implemented yet" },
//                "resume" => new { Success = false, Message = "Resume not implemented yet" },
//                _ => new { Success = false, Message = $"Unknown command: {command}" }
//            };
//        }

//        private Task<object> GetStatusAsync()
//        {
//            var basePath = _options.BasePath;
//            var incomingPath = Path.Combine(basePath, _options.IncomingFolder);
//            var processingPath = Path.Combine(basePath, _options.ProcessingFolder);
//            var compressedPath = Path.Combine(basePath, _options.CompressedFolder);
//            var failedPath = Path.Combine(basePath, _options.FailedFolder);

//            var imageExtensions = new[] { ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif" };
//            var getFileCount = (string path) => Directory.Exists(path)
//                ? Directory.GetFiles(path).Count(f => imageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
//                : 0;

//            var getFolderSize = (string path) => Directory.Exists(path)
//                ? Directory.GetFiles(path).Sum(f => 
//                {
//                    try
//                    {
//                        return new FileInfo(f).Length;
//                    }
//                    catch
//                    {
//                        return 0L;
//                    }
//                })
//                : 0;

//            var result = new
//            {
//                Status = "running",
//                Folders = new
//                {
//                    Incoming = new { Count = getFileCount(incomingPath), SizeBytes = getFolderSize(incomingPath) },
//                    Processing = new { Count = getFileCount(processingPath), SizeBytes = getFolderSize(processingPath) },
//                    Compressed = new { Count = getFileCount(compressedPath), SizeBytes = getFolderSize(compressedPath) },
//                    Failed = new { Count = getFileCount(failedPath), SizeBytes = getFolderSize(failedPath) }
//                },
//                TotalSizeBytes = getFolderSize(incomingPath) + getFolderSize(processingPath) +
//                                 getFolderSize(compressedPath) + getFolderSize(failedPath)
//            };

//            return Task.FromResult<object>(result);
//        }

//        private async Task<object> TriggerSyncAsync(CancellationToken cancellationToken)
//        {
//            try
//            {
//                await _fileProcessor.ProcessFilesAsync(cancellationToken);
//                return new { Success = true, Message = "Sync triggered" };
//            }
//            catch (Exception ex)
//            {
//                _logger.LogError(ex, "Error triggering sync");
//                return new { Success = false, Message = ex.Message };
//            }
//        }
//    }
//}
