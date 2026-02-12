using System;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using ImageDealerUI.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Contracts.NamedPipe;

namespace ImageDealerUI.Services
{
    public sealed class NamedPipeClient
    {
        private readonly ILogger<NamedPipeClient> _logger;
        private readonly NamedPipeOptions _options;

        private readonly Channel<PendingCommand> _commandQueue = Channel.CreateUnbounded<PendingCommand>();
        private readonly Channel<string> _inbound = Channel.CreateUnbounded<string>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

        private CancellationTokenSource? _cts;
        private Task? _backgroundTask;

        public event Func<string, bool, Task>? OnMessage;

        private int GetRetryDelay(int failures) => Math.Min(_options.ConnectTimeoutMs * (1 << Math.Min(failures, 6)), 30000);

        public NamedPipeClient(NamedPipeOptions options, ILogger<NamedPipeClient> logger)
        {
            _logger = logger;
            _options = options;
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
                using var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                using var pipe = new NamedPipeClientStream(".", _options.Name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Impersonation);

                try
                {
                    _logger?.LogInformation("Connecting to pipe…");
                    await pipe.ConnectAsync(connectionCts.Token);
                    _logger?.LogInformation("Connected");

                    failures = 0;
                    var ss = new StreamString(pipe);

                    var readerTask = RunReadLoopAsync(ss, connectionCts.Token);
                    var writerTask = RunWriteLoopAsync(ss, connectionCts.Token);
                    var routerTask = RunRouterLoopAsync(connectionCts.Token);

                    await Task.WhenAny(readerTask, writerTask, routerTask);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    failures++;
                    _logger?.LogWarning(ex, "Pipe failure, reconnecting");

                    while (_commandQueue.Reader.TryRead(out var pending))
                    {
                        pending.Tcs.TrySetException(new Exception("Connection lost before command could be sent."));
                    }
                }
                finally
                {
                    connectionCts.Cancel();
                }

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
            var pending = new PendingCommand(command, tcs);

            await _commandQueue.Writer.WriteAsync(pending, ct);

            try
            {
                return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            }
            catch (TimeoutException)
            {
                _logger?.LogWarning("Command '{Command}' timed out.", command);
                tcs.TrySetCanceled();
                throw;
            }
            catch (OperationCanceledException)
            {
                tcs.TrySetCanceled();
                throw;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Command '{Command}' failed.", command);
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
        }

        private async Task RunWriteLoopAsync(StreamString ss, CancellationToken ct)
        {
            try
            {
                await foreach (var cmd in _commandQueue.Reader.ReadAllAsync(ct))
                    await ss.WriteStringAsync(cmd.Command, ct);
            }
            catch { }
        }

        private async Task RunRouterLoopAsync(CancellationToken ct)
        {
            try
            {
                await foreach (var raw in _inbound.Reader.ReadAllAsync(ct))
                {
                    var (payload, isPush) = PipeProtocol.Parse(raw);

                    if (OnMessage != null)
                    {
                        _ = Task.Run(() => OnMessage(payload, isPush), CancellationToken.None);
                    }
                }
            }
            catch { }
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