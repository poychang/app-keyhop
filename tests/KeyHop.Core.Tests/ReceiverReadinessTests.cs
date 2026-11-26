using Xunit;

namespace KeyHop.Core.Tests;

public sealed class ReceiverReadinessTests
{
    private static ReceiverSnapshot Ready => new(true, "expected", true, true, "expected", "expected", false);

    [Fact]
    public void PairingAndConnectionAloneDoNotAuthorizeInput()
    {
        Assert.Equal(ReceiverState.AwaitingAuthorization,
            ReceiverReadiness.Evaluate(Ready with { AuthorizedDeviceId = null }));
        Assert.Equal(ReceiverState.AwaitingPairing,
            ReceiverReadiness.Evaluate(Ready with { Paired = false }));
        Assert.Equal(ReceiverState.AwaitingChannels,
            ReceiverReadiness.Evaluate(Ready with { MouseDeviceId = null }));
    }

    [Theory]
    [InlineData("unexpected", "expected")]
    [InlineData("expected", "unexpected")]
    [InlineData("unexpected", "unexpected")]
    public void ChannelsCannotBelongToAnotherReceiver(string keyboard, string mouse)
    {
        Assert.Equal(ReceiverState.AwaitingChannels,
            ReceiverReadiness.Evaluate(Ready with { KeyboardDeviceId = keyboard, MouseDeviceId = mouse }));
    }

    [Fact]
    public void ReadinessIsLostOnDisconnectStopOrSuspend()
    {
        Assert.Equal(ReceiverState.Ready, ReceiverReadiness.Evaluate(Ready));
        Assert.Equal(ReceiverState.AwaitingChannels,
            ReceiverReadiness.Evaluate(Ready with { Connected = false }));
        Assert.Equal(ReceiverState.Unavailable,
            ReceiverReadiness.Evaluate(Ready with { Advertising = false }));
        Assert.Equal(ReceiverState.Suspended,
            ReceiverReadiness.Evaluate(Ready with { Suspended = true }));
    }
}
