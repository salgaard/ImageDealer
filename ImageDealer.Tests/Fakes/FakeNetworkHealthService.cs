using System;
using System.Threading;
using System.Threading.Tasks;
using ImageDealer.Services.BackgroundServices;

namespace ImageDealer.Tests.Fakes;

internal sealed class FakeNetworkHealthService : INetworkHealthService
{
    private readonly TaskCompletionSource _onlineTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsApiReachable { get; private set; } = true;

    public DateTimeOffset? LastCheckUtc => DateTimeOffset.UtcNow;

    public void SetApiReachable(bool reachable)
    {
        IsApiReachable = reachable;
        if (reachable)
        {
            _onlineTcs.TrySetResult();
        }
    }

    public Task WaitForOnlineAsync(CancellationToken cancellationToken)
        => IsApiReachable ? Task.CompletedTask : _onlineTcs.Task.WaitAsync(cancellationToken);
}

