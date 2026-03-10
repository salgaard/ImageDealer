using ImageDealer.Services;

namespace ImageDealer.Tests;

public class ProcessingControllerServiceTests
{
    [Fact]
    public void IsAutoEnabled_Initially_ReturnsTrue()
    {
        var controller = new ProcessingControllerService();

        Assert.True(controller.IsAutoEnabled);
    }

    [Fact]
    public void StopAuto_WhenEnabled_SetsDisabled()
    {
        var controller = new ProcessingControllerService();

        controller.StopAuto();

        Assert.False(controller.IsAutoEnabled);
    }

    [Fact]
    public void StartAuto_WhenDisabled_SetsEnabled()
    {
        var controller = new ProcessingControllerService();
        controller.StopAuto();

        controller.StartAuto();

        Assert.True(controller.IsAutoEnabled);
    }

    [Fact]
    public void StartAuto_WhenAlreadyEnabled_IsNoOp()
    {
        var controller = new ProcessingControllerService();

        controller.StartAuto();

        Assert.True(controller.IsAutoEnabled);
    }

    [Fact]
    public async Task WaitForAutoEnabledAsync_WhenEnabled_ReturnsImmediately()
    {
        var controller = new ProcessingControllerService();

        await controller.WaitForAutoEnabledAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WaitForAutoDisabledAsync_WhenDisabled_ReturnsImmediately()
    {
        var controller = new ProcessingControllerService();
        controller.StopAuto();

        await controller.WaitForAutoDisabledAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WaitForAutoDisabledAsync_WhenEnabled_CompletesWhenStopAutoCalled()
    {
        var controller = new ProcessingControllerService();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var waitTask = controller.WaitForAutoDisabledAsync(cts.Token);
        await Task.Delay(50);
        Assert.False(waitTask.IsCompleted);

        controller.StopAuto();

        await waitTask;
    }

    [Fact]
    public async Task WaitForAutoEnabledAsync_WhenDisabled_CompletesWhenStartAutoCalled()
    {
        var controller = new ProcessingControllerService();
        controller.StopAuto();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var waitTask = controller.WaitForAutoEnabledAsync(cts.Token);
        await Task.Delay(50);
        Assert.False(waitTask.IsCompleted);

        controller.StartAuto();

        await waitTask;
    }

    [Fact]
    public async Task WaitForAutoEnabledAsync_WhenCancelled_Throws()
    {
        var controller = new ProcessingControllerService();
        controller.StopAuto();
        var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => controller.WaitForAutoEnabledAsync(cts.Token));
    }

    [Fact]
    public async Task WaitForAutoDisabledAsync_WhenCancelled_Throws()
    {
        var controller = new ProcessingControllerService();
        var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => controller.WaitForAutoDisabledAsync(cts.Token));
    }
}
