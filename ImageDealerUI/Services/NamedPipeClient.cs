using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Shared;

namespace ImageDealerUI.Services
{
    public sealed class NamedPipeClient
    {
        private readonly string _pipeName;
        private readonly int _reconnectDelayMs;
        private readonly ILogger<NamedPipeClient>? _logger;

        private readonly Channel<PendingCommand> _commandQueue = Channel.CreateUnbounded<PendingCommand>();
        private readonly Channel<string> _inbound = Channel.CreateUnbounded<string>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

        private CancellationTokenSource? _cts;
        private Task? _backgroundTask;

        public event Func<string, Task>? OnServerPush;
        public event Func<string, Task>? OnServerResponse;

        private int GetRetryDelay(int failures) => Math.Min(_reconnectDelayMs * (1 << Math.Min(failures, 6)), 30000);

        public NamedPipeClient(string pipeName = "ImageDealerPipe", int reconnectDelayMs = 2000, ILogger<NamedPipeClient>? logger = null)
        {
            _pipeName = pipeName;
            _reconnectDelayMs = reconnectDelayMs;
            _logger = logger;
        }

        public void Start()
        {
            if (_cts != null) return;

            _cts = new CancellationTokenSource();
            _backgroundTask = Task.Run(() => BackgroundLoopAsync(_cts.Token));
        }

        private async Task BackgroundLoopAsync(CancellationToken stoppingToken)
        {
            _logger?.LogInformation("NamedPipeClient starting");
            int failures = 0;

            while (!stoppingToken.IsCancellationRequested)
            {
                using var pipe = new NamedPipeClientStream(
                    ".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Impersonation);

                try
                {
                    _logger?.LogInformation("Connecting to pipe…");
                    await pipe.ConnectAsync(stoppingToken);
                    _logger?.LogInformation("Connected");

                    failures = 0;
                    var ss = new StreamString(pipe);

                    var readerTask = RunReadLoopAsync(ss, stoppingToken);
                    var writerTask = RunWriteLoopAsync(ss, stoppingToken);
                    var routerTask = RunRouterLoopAsync(stoppingToken);

                    await Task.WhenAny(readerTask, writerTask, routerTask);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    failures++;
                    _logger?.LogWarning(ex, "Pipe failure, reconnecting");
                }

                while (_commandQueue.Reader.TryRead(out var pending))
                    pending.Tcs.TrySetResult(null);

                await Task.Delay(GetRetryDelay(failures), stoppingToken);
            }

            _logger?.LogInformation("NamedPipeClient stopped");
        }

        public async Task StopAsync()
        {
            if (_cts == null) return;

            _cts.Cancel();
            try { if (_backgroundTask != null) await _backgroundTask; } catch { }

            _cts.Dispose();
            _cts = null;
            _backgroundTask = null;

            while (_commandQueue.Reader.TryRead(out var cmd))
                cmd.Tcs.TrySetResult(null);
        }

        public async Task<string?> SendCommandAsync(string command, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(command))
                throw new ArgumentNullException(nameof(command));

            var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            await _commandQueue.Writer.WriteAsync(new PendingCommand(command, tcs), ct);

            try
            {
                return await tcs.Task.WaitAsync(ct);
            }
            catch
            {
                tcs.TrySetResult(null);
                return null;
            }
        }

        private async Task RunReadLoopAsync(StreamString ss, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var msg = await ss.ReadStringAsync(ct);
                    if (string.IsNullOrEmpty(msg)) break;

                    await _inbound.Writer.WriteAsync(msg, ct);
                }
            }
            catch { }
            finally
            {
                _inbound.Writer.TryComplete();
            }
        }

        private async Task RunWriteLoopAsync(StreamString ss, CancellationToken ct)
        {
            try
            {
                await foreach (var cmd in _commandQueue.Reader.ReadAllAsync(ct))
                {
                    await ss.WriteStringAsync(cmd.Command, ct);
                }
            }
            catch { }
        }

        private async Task RunRouterLoopAsync(CancellationToken ct)
        {
            try
            {
                await foreach (var message in _inbound.Reader.ReadAllAsync(ct))
                {
                    var pipeMessage = PipeProtocol.Deserialize(message);

                    switch (pipeMessage)
                    {
                        case PushMessage push:
                            if (OnServerPush != null)
                                await OnServerPush(push.Payload);
                            break;

                        case ResponseMessage response:
                            if (OnServerResponse != null)
                                await OnServerResponse(response.Payload);
                            break;
                    }
                }
            }
            catch { /* ignore for now */ }
        }
    }

    internal sealed class PendingCommand
    {
        public string Command { get; }
        public TaskCompletionSource<string?> Tcs { get; }

        public PendingCommand(string command, TaskCompletionSource<string?> tcs)
        {
            Command = command;
            Tcs = tcs;
        }
    }
}
