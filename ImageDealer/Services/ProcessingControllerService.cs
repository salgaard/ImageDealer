namespace ImageDealer.Services
{
    /// <summary>
    /// Abstraction for controlling pipeline auto-processing (start/stop) and waiting for state changes.
    /// </summary>
    public interface IProcessingController
    {
        /// <summary>True when automatic compression and upload processing is enabled.</summary>
        bool IsAutoEnabled { get; }

        /// <summary>Enables automatic processing and releases any waiters.</summary>
        void StartAuto();

        /// <summary>Disables automatic processing and releases any waiters.</summary>
        void StopAuto();

        /// <summary>Completes when auto-processing is enabled (returns immediately if already enabled).</summary>
        Task WaitForAutoEnabledAsync(CancellationToken ct);

        /// <summary>Completes when auto-processing is disabled (returns immediately if already disabled).</summary>
        Task WaitForAutoDisabledAsync(CancellationToken ct);
    }

    /// <summary>
    /// Thread-safe controller for the pipeline auto-processing flag; allows the
    /// UI to start/stop automatic compression and upload, and services to wait
    /// when auto is disabled.
    /// </summary>
    public sealed class ProcessingControllerService : IProcessingController
    {
        private readonly object _lock = new();
        private volatile bool _autoEnabled = true;

        private TaskCompletionSource _enabledTcs;
        private TaskCompletionSource _disabledTcs;

        /// <summary>Creates the controller with auto-processing enabled by default.</summary>
        public ProcessingControllerService()
        {
            _enabledTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _enabledTcs.SetResult();
            _disabledTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>True when automatic compression and upload processing is enabled.</summary>
        public bool IsAutoEnabled => _autoEnabled;

        /// <summary>Enables automatic processing and releases any waiters.</summary>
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

        /// <summary>Disables automatic processing and releases any waiters.</summary>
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

        /// <summary>Completes when auto-processing is enabled (returns immediately if already enabled).</summary>
        public Task WaitForAutoEnabledAsync(CancellationToken ct) =>
            _enabledTcs.Task.WaitAsync(ct);

        /// <summary>Completes when auto-processing is disabled (returns immediately if already disabled).</summary>
        public Task WaitForAutoDisabledAsync(CancellationToken ct) =>
            _disabledTcs.Task.WaitAsync(ct);
    }
}