using ImageDealerUI.Models;
using Microsoft.Extensions.Logging;
using Shared.Contracts.NamedPipe;
using Shared.Serialization;
using System;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace ImageDealerUI.Services;

/// <summary>
/// Resilient client for the ImageDealer named pipe endpoint, handling
/// reconnection, request/response correlation and push notifications.
/// </summary>
public sealed class NamedPipeClient : IAsyncDisposable
{
    private static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(5);

    private readonly ILogger<NamedPipeClient>? _logger;
    private readonly NamedPipeOptions _options;

    private readonly Channel<string> _outbound = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true });

    private readonly ConcurrentDictionary<string, TaskCompletionSource<string?>> _pending = new();

    private CancellationTokenSource? _cts;
    private Task? _backgroundTask;

    /// <summary>Raised when the server pushes a status update.</summary>
    public event Action<string>? PushReceived;

    /// <summary>Creates the pipe client with options and optional logger.</summary>
    public NamedPipeClient(NamedPipeOptions options, ILogger<NamedPipeClient>? logger = null)
    {
        _options = options;
        _logger = logger;
    }

    /// <summary>Starts the background connection loop.</summary>
    public void Start()
    {
        if (_cts is not null) return;

        _cts = new CancellationTokenSource();
        _backgroundTask = Task.Run(() => BackgroundLoopAsync(_cts.Token));
    }

    /// <summary>Sends a command and waits for the response with optional timeout.</summary>
    public async Task<string?> SendCommandAsync(
        string command,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        var msg = PipeProtocol.Request(command);
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        _pending[msg.Id!] = tcs;

        try
        {
            await _outbound.Writer.WriteAsync(JsonHelper.Serialize(msg), ct).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(timeout ?? DefaultCommandTimeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger?.LogWarning("Command '{Command}' timed out (id={Id})", command, msg.Id);
            tcs.TrySetCanceled();
            throw;
        }
        catch (OperationCanceledException)
        {
            tcs.TrySetCanceled();
            throw;
        }
        finally
        {
            _pending.TryRemove(msg.Id!, out _);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is null) return;

        _cts.Cancel();

        try { if (_backgroundTask is not null) await _backgroundTask.ConfigureAwait(false); }
        catch (OperationCanceledException) { }

        _cts.Dispose();
        _cts = null;
        _backgroundTask = null;

        FailAllPending(new ObjectDisposedException(nameof(NamedPipeClient)));
    }

    private async Task BackgroundLoopAsync(CancellationToken stopping)
    {
        _logger?.LogInformation("NamedPipeClient starting");
        int failures = 0;

        while (!stopping.IsCancellationRequested)
        {
            using var pipe = new NamedPipeClientStream(
                ".", _options.Name,
                PipeDirection.InOut,
                PipeOptions.Asynchronous,
                TokenImpersonationLevel.Impersonation);

            try
            {
                _logger?.LogDebug("Connecting to pipe '{Name}'…", _options.Name);
                await pipe.ConnectAsync(stopping).ConfigureAwait(false);
                _logger?.LogInformation("Pipe connected");

                failures = 0;

                await RunConnectionAsync(new StreamString(pipe), stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                failures++;
                _logger?.LogWarning(ex, "Pipe connection failed (attempt {N})", failures);
            }
            finally
            {
                FailAllPending(new Exception("Pipe connection lost."));
            }

            await Task.Delay(GetRetryDelay(failures), stopping).ConfigureAwait(false);
        }

        _logger?.LogInformation("NamedPipeClient stopped");
    }

    private async Task RunConnectionAsync(StreamString ss, CancellationToken stopping)
    {
        using var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(stopping);

        try
        {
            var reader = RunReadLoopAsync(ss, connectionCts.Token);
            var writer = RunWriteLoopAsync(ss, connectionCts.Token);

            _ = reader.ContinueWith(_ => connectionCts.Cancel(), CancellationToken.None);
            _ = writer.ContinueWith(_ => connectionCts.Cancel(), CancellationToken.None);

            await Task.WhenAll(reader, writer).ConfigureAwait(false);
        }
        finally
        {
            connectionCts.Cancel();
        }
    }

    private async Task RunReadLoopAsync(StreamString ss, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var raw = await ss.ReadStringAsync(ct).ConfigureAwait(false);
                if (raw is null) break;

                var msg = JsonHelper.Deserialize<PipeMessage>(raw);
                if (msg is null)
                {
                    _logger?.LogWarning("Received malformed frame, skipping");
                    continue;
                }

                switch (msg.Type)
                {
                    case PipeMessageType.Response:
                        if (msg.Id is not null && _pending.TryRemove(msg.Id, out var tcs))
                            tcs.TrySetResult(msg.Payload);
                        else
                            _logger?.LogWarning("Response arrived with no matching request (id={Id})", msg.Id);
                        break;

                    case PipeMessageType.Push:
                        if (PushReceived is { } handler)
                            ThreadPool.QueueUserWorkItem(_ => handler(msg.Payload));
                        break;

                    default:
                        _logger?.LogWarning("Unexpected message type from server: {Type}", msg.Type);
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Read loop exited");
        }
    }

    private async Task RunWriteLoopAsync(StreamString ss, CancellationToken ct)
    {
        try
        {
            await foreach (var frame in _outbound.Reader.ReadAllAsync(ct))
                await ss.WriteStringAsync(frame, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Write loop exited");
        }
    }

    private void FailAllPending(Exception reason)
    {
        foreach (var key in _pending.Keys)
            if (_pending.TryRemove(key, out var tcs))
                tcs.TrySetException(reason);
    }

    private int GetRetryDelay(int failures) =>
        Math.Min(_options.ConnectTimeoutMs * (1 << Math.Min(failures, 6)), 30_000);
}