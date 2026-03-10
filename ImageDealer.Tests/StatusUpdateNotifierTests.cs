using ImageDealer.Services;

namespace ImageDealer.Tests;

public class StatusUpdateNotifierTests
{
    [Fact]
    public void HasSubscribers_WhenNoSubscribers_ReturnsFalse()
    {
        var notifier = new StatusUpdateNotifier();

        Assert.False(notifier.HasSubscribers);
    }

    [Fact]
    public void HasSubscribers_WhenSubscriberAdded_ReturnsTrue()
    {
        var notifier = new StatusUpdateNotifier();
        notifier.StatusUpdateRequested += (_, _) => { };

        Assert.True(notifier.HasSubscribers);
    }

    [Fact]
    public void HasSubscribers_WhenSubscriberRemoved_ReturnsFalse()
    {
        var notifier = new StatusUpdateNotifier();
        void Handler(object? sender, StatusUpdateEventArgs e) { }
        notifier.StatusUpdateRequested += Handler;
        notifier.StatusUpdateRequested -= Handler;

        Assert.False(notifier.HasSubscribers);
    }

    [Fact]
    public void RequestStatusUpdate_WhenSubscriber_InvokesHandler()
    {
        var notifier = new StatusUpdateNotifier();
        var invoked = false;
        notifier.StatusUpdateRequested += (_, _) => invoked = true;

        notifier.RequestStatusUpdate();

        Assert.True(invoked);
    }

    [Fact]
    public void RequestStatusUpdate_WhenNoSubscriber_DoesNotThrow()
    {
        var notifier = new StatusUpdateNotifier();

        notifier.RequestStatusUpdate();
    }

    [Fact]
    public void RequestStatusUpdateIfNeeded_WhenFirstCall_InvokesHandler()
    {
        var notifier = new StatusUpdateNotifier();
        var invoked = false;
        notifier.StatusUpdateRequested += (_, _) => invoked = true;

        notifier.RequestStatusUpdateIfNeeded();

        Assert.True(invoked);
    }

    [Fact]
    public void RequestStatusUpdateIfNeeded_WhenCalledWithinOneSecond_DoesNotInvokeAgain()
    {
        var notifier = new StatusUpdateNotifier();
        var invokedCount = 0;
        notifier.StatusUpdateRequested += (_, _) => invokedCount++;

        notifier.RequestStatusUpdateIfNeeded();
        notifier.RequestStatusUpdateIfNeeded();

        Assert.Equal(1, invokedCount);
    }

    [Fact]
    public void RequestStatusUpdateIfNeeded_WhenCalledAfterOneSecond_InvokesAgain()
    {
        var notifier = new StatusUpdateNotifier();
        var invokedCount = 0;
        notifier.StatusUpdateRequested += (_, _) => invokedCount++;

        notifier.RequestStatusUpdateIfNeeded();
        Thread.Sleep(1100);
        notifier.RequestStatusUpdateIfNeeded();

        Assert.Equal(2, invokedCount);
    }
}
