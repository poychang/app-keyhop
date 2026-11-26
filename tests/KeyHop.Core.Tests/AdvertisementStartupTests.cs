using Xunit;

namespace KeyHop.Core.Tests;

public sealed class AdvertisementStartupTests
{
    [Fact]
    public async Task BatteryRemainingCreatedDoesNotFailHidStartup()
    {
        var hid = new AdvertisementLifecycle();
        var battery = new AdvertisementLifecycle();
        var batteryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hid.Observe(AdvertisementStatus.Started);

        bool ready = await AdvertisementStartup.WaitAsync(
            Task.CompletedTask, batteryStarted.Task,
            () => hid.Progress == AdvertisementProgress.Started, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(ready);
        Assert.Equal(AdvertisementStatus.Created, battery.LastStatus);
        Assert.False(batteryStarted.Task.IsCompleted);
    }

    [Theory]
    [InlineData(AdvertisementStatus.Aborted, false)]
    [InlineData(AdvertisementStatus.Stopped, false)]
    [InlineData(AdvertisementStatus.Incomplete, false)]
    [InlineData(AdvertisementStatus.Started, true)]
    public async Task HidFailureDuringBatteryWaitPreventsStartup(AdvertisementStatus status, bool hasError)
    {
        var hid = new AdvertisementLifecycle();
        var batteryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hid.Observe(AdvertisementStatus.Started);
        var startup = AdvertisementStartup.WaitAsync(
            Task.CompletedTask, batteryStarted.Task,
            () => hid.Progress == AdvertisementProgress.Started, CancellationToken.None);
        Assert.False(startup.IsCompleted);

        hid.Observe(status, hasError);
        batteryStarted.SetResult();

        Assert.False(await startup);
    }

    [Fact]
    public async Task CurrentAdvertisingStateIsRecheckedWhenBatteryWaitExpires()
    {
        bool advertising = true;
        var batteryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startup = AdvertisementStartup.WaitAsync(
            Task.CompletedTask, batteryStarted.Task,
            () => Volatile.Read(ref advertising), CancellationToken.None);
        Assert.False(startup.IsCompleted);

        Volatile.Write(ref advertising, false);

        Assert.False(await startup.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task CancellationDuringBatteryWaitPreventsStartup()
    {
        using var cancellation = new CancellationTokenSource();
        var batteryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startup = AdvertisementStartup.WaitAsync(
            Task.CompletedTask, batteryStarted.Task, () => true, cancellation.Token);
        Assert.False(startup.IsCompleted);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startup);
    }

    [Fact]
    public async Task BatteryStartedDoesNotReplaceRequiredHidStartup()
    {
        var hidStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await Assert.ThrowsAsync<TimeoutException>(() => AdvertisementStartup.WaitAsync(
            hidStarted.Task, Task.CompletedTask, () => true, CancellationToken.None));
    }
}
