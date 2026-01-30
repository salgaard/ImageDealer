using System.Threading;

namespace ImageDealer.Services
{
    /// <summary>
    /// Simple controller shared via DI to enable/disable automatic processing.
    /// </summary>
    public sealed class ProcessingController
    {
        // volatile for simple thread-safety
        private volatile int _autoEnabled = 1;

        public bool IsAutoEnabled => _autoEnabled != 0;

        public void StartAuto() => Interlocked.Exchange(ref _autoEnabled, 1);

        public void StopAuto() => Interlocked.Exchange(ref _autoEnabled, 0);
    }
}