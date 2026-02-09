using System.Threading;

namespace ImageDealer.Services
{
    public sealed class ProcessingControllerService
    {
        private volatile int _autoEnabled = 1;
        private readonly SemaphoreSlim _autoEnabledSignal = new(0, 1);

        public bool IsAutoEnabled => _autoEnabled != 0;

        public void StartAuto()
        {
            if (Interlocked.Exchange(ref _autoEnabled, 1) == 0)
            {
                try
                {
                    _autoEnabledSignal.Release();
                }
                catch (SemaphoreFullException)
                {
                    // Already signaled, ignore
                }
            }
        }

        public void StopAuto() => Interlocked.Exchange(ref _autoEnabled, 0);

        public Task WaitForAutoEnabledAsync(CancellationToken ct) => _autoEnabledSignal.WaitAsync(ct);
    }
}