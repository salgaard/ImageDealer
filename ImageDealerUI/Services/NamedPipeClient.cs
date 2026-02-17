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
/// Persistent named-pipe client with automatic reconnection.
///
/// • Uses a message envelope with correlation IDs so request/response matching
///   is by ID, not by position — safe even if the server ever pipelines responses.
/// • Push messages (server-initiated status updates) are delivered via <see cref="PushReceived"/>.
/// • Implements <see cref="IAsyncDisposable"/> for clean shutdown.
/// </summary>
public sealed class NamedPipeClient : IAsyncDisposable
{
    // ── Config ───────────────────────────────────────────────────────────────

    private static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(5);

    // ── State ────────────────────────────────────────────────────────────────

    private readonly ILogger<NamedPipeClient>? _logger;
    private readonly NamedPipeOptions _options;

    /// <summary>Outbound wire strings waiting to be written to the pipe.</summary>
    private readonly Channel<string> _outbound = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true });

    /// <summary>
    /// Live requests keyed by their correlation ID.
    /// ConcurrentDictionary because SendCommandAsync and the read-loop run on different threads.
    /// </summary>
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string?>> _pending = new();

    private CancellationTokenSource? _cts;
    private Task? _backgroundTask;

    // ── Public API ───────────────────────────────────────────────────────────

    /// <summary>
    /// Raised on the thread-pool when the server sends an unsolicited Push message.
    /// The argument is the raw JSON payload.
    /// </summary>
    public event Action<string>? PushReceived;

    public NamedPipeClient(NamedPipeOptions options, ILogger<NamedPipeClient>? logger = null)
    {
        _options = options;
        _logger = logger;
    }

    public void Start()
    {
        if (_cts is not null) return;

        _cts = new CancellationTokenSource();
        _backgroundTask = Task.Run(() => BackgroundLoopAsync(_cts.Token));
    }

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
            await _outbound.Writer.WriteAsync(JsonHelper.Serialize(msg), ct);
            return await tcs.Task.WaitAsync(timeout ?? DefaultCommandTimeout, ct);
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

        try { if (_backgroundTask is not null) await _backgroundTask; }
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
            using var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(stopping);

            using var pipe = new NamedPipeClientStream(
                ".", _options.Name,
                PipeDirection.InOut,
                PipeOptions.Asynchronous,
                TokenImpersonationLevel.Impersonation);

            try
            {
                _logger?.LogDebug("Connecting to pipe '{Name}'…", _options.Name);
                await pipe.ConnectAsync(connectionCts.Token);
                _logger?.LogInformation("Pipe connected");

                failures = 0;
                var ss = new StreamString(pipe);

                var reader = RunReadLoopAsync(ss, connectionCts.Token);
                var writer = RunWriteLoopAsync(ss, connectionCts.Token);

                await Task.WhenAny(reader, writer);
                connectionCts.Cancel();
                await Task.WhenAll(reader, writer);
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
                connectionCts.Cancel();
                FailAllPending(new Exception("Pipe connection lost."));
            }

            var delay = GetRetryDelay(failures);
            _logger?.LogDebug("Reconnecting in {Ms} ms…", delay);
            await Task.Delay(delay, stopping).ConfigureAwait(false);
        }

        _logger?.LogInformation("NamedPipeClient stopped");
    }

    private async Task RunReadLoopAsync(StreamString ss, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var raw = await ss.ReadStringAsync(ct);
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
                await ss.WriteStringAsync(frame, ct);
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