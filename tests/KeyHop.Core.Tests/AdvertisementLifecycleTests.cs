using Xunit;

namespace KeyHop.Core.Tests;

public sealed class AdvertisementLifecycleTests
{
    [Fact]
    public void InitialAbortWithoutErrorWaitsForActualStartup()
    {
        var lifecycle = new AdvertisementLifecycle();
        Assert.Equal(AdvertisementProgress.Waiting, lifecycle.Observe(AdvertisementStatus.Aborted));
        Assert.Equal(AdvertisementProgress.Waiting, lifecycle.Observe(AdvertisementStatus.Aborted));
        Assert.Equal(AdvertisementProgress.Started, lifecycle.Observe(AdvertisementStatus.Started));
    }

    [Fact]
    public void EachServiceMustStartAndAnAlreadyStartedServiceMustNotIgnoreAbort()
    {
        var hid = new AdvertisementLifecycle();
        var battery = new AdvertisementLifecycle();
        Assert.Equal(AdvertisementProgress.Waiting, hid.Observe(AdvertisementStatus.Aborted));
        Assert.Equal(AdvertisementProgress.Started, hid.Observe(AdvertisementStatus.Started));
        Assert.Equal(AdvertisementProgress.Waiting, battery.Observe(AdvertisementStatus.Aborted));
        Assert.Equal(AdvertisementProgress.Failed, hid.Observe(AdvertisementStatus.Aborted));
        Assert.Equal(AdvertisementProgress.Started, battery.Observe(AdvertisementStatus.Started));
        Assert.Equal(AdvertisementProgress.Failed, hid.Observe(AdvertisementStatus.Started));
    }

    [Theory]
    [InlineData(AdvertisementStatus.Aborted)]
    [InlineData(AdvertisementStatus.Started)]
    [InlineData(AdvertisementStatus.Created)]
    public void ExplicitErrorsFailImmediatelyAndCannotRecover(AdvertisementStatus status)
    {
        var lifecycle = new AdvertisementLifecycle();
        Assert.Equal(AdvertisementProgress.Failed, lifecycle.Observe(status, hasError: true));
        Assert.Equal(AdvertisementProgress.Failed, lifecycle.Observe(AdvertisementStatus.Started));
    }

    [Theory]
    [InlineData(AdvertisementStatus.Stopped)]
    [InlineData(AdvertisementStatus.Incomplete)]
    public void StoppedOrIncompleteAdvertisingIsNotAcceptedDuringStartup(AdvertisementStatus status)
    {
        var lifecycle = new AdvertisementLifecycle();
        Assert.Equal(AdvertisementProgress.Failed, lifecycle.Observe(status));
        Assert.Equal(AdvertisementProgress.Failed, lifecycle.Observe(AdvertisementStatus.Started));
    }
}
