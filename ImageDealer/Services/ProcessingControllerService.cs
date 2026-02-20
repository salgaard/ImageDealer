using System.Threading;

namespace ImageDealer.Services
{
    public sealed class ProcessingControllerService
    {
        private readonly object _lock = new();
        private volatile bool _autoEnabled = true;

        // Both TCS complete for ALL waiters simultaneously (broadcast)
        private TaskCompletionSource _enabledTcs;
        private TaskCompletionSource _disabledTcs;

        public ProcessingControllerService()
        {
            // Auto starts enabled, so _enabledTcs is pre-completed
            _enabledTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _enabledTcs.SetResult();
            _disabledTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public bool IsAutoEnabled => _autoEnabled;

        public void StartAuto()
        {
            lock (_lock)
            {
                if (_autoEnabled) return;
                _autoEnabled = true;
                _disabledTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _enabledTcs.TrySetResult();
            }
        }

        public void StopAuto()
        {
            lock (_lock)
            {
                if (!_autoEnabled) return;
                _autoEnabled = false;
                _enabledTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _disabledTcs.TrySetResult();
            }
        }

        // Awaiting this returns immediately if already enabled
        public Task WaitForAutoEnabledAsync(CancellationToken ct) =>
            _enabledTcs.Task.WaitAsync(ct);

        // Awaiting this returns immediately if already disabled
        public Task WaitForAutoDisabledAsync(CancellationToken ct) =>
            _disabledTcs.Task.WaitAsync(ct);
    }
}