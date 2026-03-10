using System;

namespace ImageDealer.Services
{
    /// <summary>
    /// Abstraction for requesting status refreshes to connected UI clients.
    /// </summary>
    public interface IStatusUpdateNotifier
    {
        /// <summary>Raised when a status refresh is requested for connected UI clients.</summary>
        event EventHandler<StatusUpdateEventArgs>? StatusUpdateRequested;

        /// <summary>True if at least one subscriber is listening for status updates.</summary>
        bool HasSubscribers { get; }

        /// <summary>Immediately raises the StatusUpdateRequested event to notify all subscribers.</summary>
        void RequestStatusUpdate();

        /// <summary>Requests a status update only if at least 1 second has passed since the last request (throttling).</summary>
        void RequestStatusUpdateIfNeeded();
    }

    /// <summary>
    /// Lightweight event source used by the pipeline to request status refreshes
    /// for connected UI clients, with optional throttling.
    /// </summary>
    public class StatusUpdateNotifier : IStatusUpdateNotifier
    {
        private readonly object _lock = new();
        private EventHandler<StatusUpdateEventArgs>? _statusUpdateRequested;
        private DateTime _lastStatusUpdate = DateTime.MinValue;

        public event EventHandler<StatusUpdateEventArgs>? StatusUpdateRequested
        {
            add
            {
                lock (_lock)
                {
                    _statusUpdateRequested += value;
                }
            }
            remove
            {
                lock (_lock)
                {
                    _statusUpdateRequested -= value;
                }
            }
        }

        /// <summary>
        /// Requests a status update only if at least 1 second has passed since the last request (throttling).
        /// </summary>
        public void RequestStatusUpdateIfNeeded()
        {
            var now = DateTime.UtcNow;
            var lastStatusUpdate = now - _lastStatusUpdate;
            if (lastStatusUpdate > TimeSpan.FromSeconds(1))
            {
                RequestStatusUpdate();
                _lastStatusUpdate = now;
            }
        }

        /// <summary>
        /// Immediately raises the StatusUpdateRequested event to notify all subscribers.
        /// </summary>
        public void RequestStatusUpdate()
        {
            EventHandler<StatusUpdateEventArgs>? handler;
            lock (_lock)
            {
                handler = _statusUpdateRequested;
            }
            handler?.Invoke(this, new StatusUpdateEventArgs());
        }

        /// <summary>True if at least one subscriber is listening for status updates.</summary>
        public bool HasSubscribers
        {
            get
            {
                lock (_lock)
                {
                    return _statusUpdateRequested != null;
                }
            }
        }
    }

    /// <summary>
    /// EventArgs for status update requests; reserved for future payload (e.g. update type).
    /// </summary>
    public class StatusUpdateEventArgs : EventArgs
    {
    }
}
