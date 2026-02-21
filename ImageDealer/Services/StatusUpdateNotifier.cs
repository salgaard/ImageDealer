using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Services
{
    public class StatusUpdateNotifier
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

        public void RequestStatusUpdateIfNeeded()
        {
            var now = DateTime.UtcNow;
            var lastStatusUpdate = now - _lastStatusUpdate;
            if (lastStatusUpdate > TimeSpan.FromSeconds(0.1))
            {
                RequestStatusUpdate();
                _lastStatusUpdate = now;
            }
        }

        private void RequestStatusUpdate()
        {
            EventHandler<StatusUpdateEventArgs>? handler;
            lock (_lock)
            {
                handler = _statusUpdateRequested;
            }
            handler?.Invoke(this, new StatusUpdateEventArgs());
        }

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

    public class StatusUpdateEventArgs : EventArgs
    {
        // Can add data here if needed, like update type, etc.
    }
}
