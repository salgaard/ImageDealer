using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ImageDealerUI.Helpers;

namespace ImageDealerUI.Services
{
    public class NamedPipeClient
    {
        private readonly string _pipeName;
        private readonly int _timeoutMs;
        private readonly ILogger<NamedPipeClient>? _logger;

        public NamedPipeClient(
            string pipeName,
            int timeoutMs = 5000,
            ILogger<NamedPipeClient>? logger = null)
        {
            _pipeName = pipeName ?? throw new ArgumentNullException(nameof(pipeName));
            _timeoutMs = timeoutMs;
            _logger = logger;
        }

        public async Task<string?> SendCommandAsync(string command, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(command))
                throw new ArgumentNullException(nameof(command));

            _logger?.LogDebug("Sending command: {Command}", command);

            try
            {
                using var pipeClient = new NamedPipeClientStream(
                    serverName: ".",
                    pipeName: _pipeName,
                    direction: PipeDirection.InOut,
                    options: PipeOptions.None,
                    impersonationLevel: TokenImpersonationLevel.Impersonation);

                _logger?.LogDebug("Connecting to server...");

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(_timeoutMs);

                await pipeClient.ConnectAsync(cts.Token);

                _logger?.LogDebug("Connected! Sending command...");

                var ss = new StreamString(pipeClient);

                await ss.WriteStringAsync(command, cancellationToken);

                string? response = await ss.ReadStringAsync(cancellationToken);

                _logger?.LogDebug("Response: {Response}", response ?? "(null)");

                return response;
            }
            catch (TimeoutException)
            {
                _logger?.LogWarning("Connection timeout after {Timeout}ms", _timeoutMs);
                return null;
            }
            catch (IOException ex)
            {
                _logger?.LogWarning(ex, "IO error communicating with server");
                return null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _logger?.LogDebug("Operation cancelled");
                return null;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error sending command: {Command}", command);
                return null;
            }
        }
    }
}