using System.Threading;

namespace ImageDealer.Services
{
    public sealed class ProcessingController
    {
        private volatile int _autoEnabled = 1;

        public bool IsAutoEnabled => _autoEnabled != 0;

        public void StartAuto() => Interlocked.Exchange(ref _autoEnabled, 1);

        public void StopAuto() => Interlocked.Exchange(ref _autoEnabled, 0);
    }
}