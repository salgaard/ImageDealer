using System;
using System.Threading;
using System.Threading.Tasks;
using ImageDealer.Services.BackgroundServices;

namespace ImageDealer.Tests.Fakes;

internal sealed class FakeNetworkHealthService : INetworkHealthService
{
    private readonly TaskCompletionSource _onlineTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsOnline { get; private set; } = true;

    public DateTimeOffset? LastCheckUtc => DateTimeOffset.UtcNow;

    public void SetOnline(bool online)
    {
        IsOnline = online;
        if (online)
        {
            _onlineTcs.TrySetResult();
        }
    }

    public Task WaitForOnlineAsync(CancellationToken cancellationToken)
        => IsOnline ? Task.CompletedTask : _onlineTcs.Task.WaitAsync(cancellationToken);
}

