using Xunit;

namespace KeyHop.Core.Tests;

public sealed class ConnectionSummaryTests
{
    private static ConnectionSummary Create(
        ReceiverState state, bool authorized = false, bool remote = false, bool bridge = true,
        bool remembered = false, bool rememberedReady = false) =>
        ConnectionSummary.Create(new(bridge, remote, authorized, state, remembered, rememberedReady));

    [Fact]
    public void Disabled_bridge_wins_over_every_other_state()
    {
        var summary = Create(ReceiverState.Ready, authorized: true, remote: true, bridge: false);
        Assert.Equal(ConnectionLevel.Fault, summary.Level);
    }

    [Fact]
    public void Remote_destination_is_reported_while_input_is_routed()
    {
        var summary = Create(ReceiverState.Ready, authorized: true, remote: true);
        Assert.Equal(ConnectionLevel.Remote, summary.Level);
        Assert.Contains("iPad", summary.Headline);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Lost_advertising_is_unavailable_even_when_authorized(bool authorized) =>
        Assert.Equal(ConnectionLevel.Unavailable, Create(ReceiverState.Unavailable, authorized).Level);

    [Fact]
    public void Authorized_ready_receiver_is_ready_and_stays_on_windows()
    {
        var summary = Create(ReceiverState.Ready, authorized: true);
        Assert.Equal(ConnectionLevel.Ready, summary.Level);
        Assert.Contains("Windows", summary.Headline);
        Assert.False(summary.CanAuthorizeRemembered);
    }

    [Theory]
    [InlineData(ReceiverState.AwaitingChannels)]
    [InlineData(ReceiverState.AwaitingPairing)]
    [InlineData(ReceiverState.Suspended)]
    public void Authorized_but_not_ready_receiver_waits(ReceiverState state) =>
        Assert.Equal(ConnectionLevel.Waiting, Create(state, authorized: true).Level);

    [Fact]
    public void Reconnected_remembered_receiver_offers_authorization_without_granting_it()
    {
        var summary = Create(ReceiverState.AwaitingAuthorization, remembered: true, rememberedReady: true);
        Assert.Equal(ConnectionLevel.NeedsAuthorization, summary.Level);
        Assert.True(summary.CanAuthorizeRemembered);
    }

    [Fact]
    public void Remembered_receiver_that_is_not_connected_gets_restart_guidance()
    {
        var summary = Create(ReceiverState.AwaitingAuthorization, remembered: true);
        Assert.Equal(ConnectionLevel.Waiting, summary.Level);
        Assert.False(summary.CanAuthorizeRemembered);
        Assert.Contains("重新配對", summary.Detail);
    }

    [Fact]
    public void Tooltip_fits_the_notify_icon_limit()
    {
        var summary = new ConnectionSummary(ConnectionLevel.Waiting, new string('字', 300), "", false);
        Assert.Equal(127, summary.Tooltip.Length);
    }

    [Fact]
    public void Notifies_when_a_ready_receiver_drops_but_not_on_the_first_observation()
    {
        var ready = Create(ReceiverState.Ready, authorized: true);
        var dropped = Create(ReceiverState.AwaitingChannels, authorized: true);
        Assert.Null(ConnectionSummary.Notify(null, dropped));
        Assert.Null(ConnectionSummary.Notify(dropped, dropped));
        var notice = ConnectionSummary.Notify(ready, dropped);
        Assert.True(notice?.Warning);
    }

    [Fact]
    public void Notifies_a_reconnect_as_information_and_a_radio_loss_as_warning()
    {
        var waiting = Create(ReceiverState.AwaitingAuthorization, remembered: true);
        var reconnected = Create(ReceiverState.AwaitingAuthorization, remembered: true, rememberedReady: true);
        var lost = Create(ReceiverState.Unavailable, remembered: true);
        Assert.False(ConnectionSummary.Notify(waiting, reconnected)?.Warning);
        Assert.True(ConnectionSummary.Notify(reconnected, lost)?.Warning);
    }

    [Fact]
    public void Does_not_notify_for_remote_to_local_because_the_bridge_reports_its_reason()
    {
        var remote = Create(ReceiverState.Ready, authorized: true, remote: true);
        var ready = Create(ReceiverState.Ready, authorized: true);
        Assert.Null(ConnectionSummary.Notify(remote, ready));
    }
}
