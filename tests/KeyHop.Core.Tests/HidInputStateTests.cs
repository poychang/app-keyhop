using Xunit;

namespace KeyHop.Core.Tests;

public sealed class HidInputStateTests
{
    [Theory]
    [InlineData(ReceiverState.Unavailable)]
    [InlineData(ReceiverState.AwaitingAuthorization)]
    [InlineData(ReceiverState.AwaitingPairing)]
    [InlineData(ReceiverState.AwaitingChannels)]
    [InlineData(ReceiverState.Suspended)]
    public void HandoffRequiresReadyAndReturnsLocallyWhenReadinessIsLost(ReceiverState lostState)
    {
        var handoff = new InputHandoff();
        Assert.False(handoff.TryEnterRemote(ReceiverState.AwaitingChannels));
        Assert.Equal(InputDestination.Windows, handoff.Destination);

        Assert.True(handoff.TryEnterRemote(ReceiverState.Ready));
        Assert.Equal(InputDestination.Receiver, handoff.Destination);
        Assert.False(handoff.ObserveReceiverState(ReceiverState.Ready));
        Assert.True(handoff.ObserveReceiverState(lostState));
        Assert.Equal(InputDestination.Windows, handoff.Destination);
        Assert.False(handoff.ReturnToWindows());
        Assert.True(handoff.TryEnterRemote(ReceiverState.Ready));
        Assert.False(handoff.TryEnterRemote(lostState));
        Assert.Equal(InputDestination.Windows, handoff.Destination);
    }

    [Theory]
    [InlineData(0x41, 0, false, 0x04)]
    [InlineData(0x30, 0, false, 0x27)]
    [InlineData(0x60, 0, false, 0x62)]
    [InlineData(0x61, 0, false, 0x59)]
    [InlineData(0x70, 0, false, 0x3A)]
    [InlineData(0x25, 0, true, 0x50)]
    [InlineData(0x10, 0x36, false, 0xE5)]
    [InlineData(0x11, 0x1D, true, 0xE4)]
    [InlineData(0x12, 0x38, true, 0xE6)]
    public void MapsWindowsKeysToHidUsages(int virtualKey, int scanCode, bool extended, byte expected)
    {
        var state = new HidInputState();
        byte[] report = Assert.IsType<byte[]>(state.UpdateKey(virtualKey, scanCode, extended, isDown: true));

        if (expected is >= 0xE0 and <= 0xE7)
            Assert.Equal(1 << (expected - 0xE0), report[0]);
        else
            Assert.Contains(expected, report.AsSpan(2).ToArray());
    }

    [Fact]
    public void TracksModifiersAndIgnoresAutoRepeatAndUnmappedKeys()
    {
        var state = new HidInputState();

        Assert.Equal(new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0 },
            state.UpdateKey(0x10, 0x2A, false, isDown: true));
        Assert.Null(state.UpdateKey(0x10, 0x2A, false, isDown: true));
        Assert.Equal(new byte[] { 0x42, 0, 0, 0, 0, 0, 0, 0 },
            state.UpdateKey(0xA5, 0x38, true, isDown: true));
        Assert.Equal(new byte[] { 0x42, 0, 0x04, 0, 0, 0, 0, 0 },
            state.UpdateKey(0x41, 0, false, isDown: true));
        Assert.Equal(new byte[] { 0x42, 0, 0, 0, 0, 0, 0, 0 },
            state.UpdateKey(0x41, 0, false, isDown: false));
        Assert.Equal(new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0 },
            state.UpdateKey(0xA5, 0x38, true, isDown: false));
        Assert.Null(state.UpdateKey(0x41, 0, false, isDown: false));
        Assert.Null(state.UpdateKey(0xFF, 0, false, isDown: true));
    }

    [Fact]
    public void SixKeyRolloverRecoversRemainingHeldKeysWhenOneIsReleased()
    {
        var state = new HidInputState();
        for (int key = 0x41; key <= 0x46; key++)
            state.UpdateKey(key, 0, false, isDown: true);

        Assert.Equal(new byte[] { 0, 0, 1, 1, 1, 1, 1, 1 },
            state.UpdateKey(0x47, 0, false, isDown: true));

        Assert.Equal(new byte[] { 0, 0, 4, 5, 6, 7, 8, 9 },
            state.UpdateKey(0x47, 0, false, isDown: false));
        Assert.Equal(new byte[] { 0, 0, 4, 5, 6, 7, 8, 0 },
            state.UpdateKey(0x46, 0, false, isDown: false));
    }

    [Fact]
    public void ReleaseAllClearsKeyboardStateAndReturnsNeutralReports()
    {
        var state = new HidInputState();
        state.UpdateKey(0x10, 0x2A, false, isDown: true);
        state.UpdateKey(0x41, 0, false, isDown: true);

        var released = state.ReleaseAll();
        Assert.Equal(new byte[8], released.Keyboard);
        Assert.Equal(new byte[4], released.Mouse);
        Assert.Equal(new byte[] { 0, 0, 0x05, 0, 0, 0, 0, 0 },
            state.UpdateKey(0x42, 0, false, isDown: true));
    }

    [Fact]
    public void MouseReportUsesRelativeMotionAndButtonState()
    {
        var state = new HidInputState();

        Assert.Equal(new byte[] { 1, 4, 0xFC, 0xFF }, state.UpdateMouse(4, -4, -1, 1));
        Assert.Equal((byte)1, state.MouseButtons);
        Assert.Equal(new byte[4], state.ReleaseAll().Mouse);
        Assert.Equal((byte)0, state.MouseButtons);
    }

    [Fact]
    public void KeyUpUsesTheOriginalPhysicalKeyWhenNumLockChangesItsVirtualKey()
    {
        var state = new HidInputState();
        state.UpdateKey(0x61, 0x4F, false, isDown: true);
        Assert.Equal(new byte[8], state.UpdateKey(0x23, 0x4F, false, isDown: false));
    }

    [Fact]
    public void PartialWheelTicksAccumulateAndDoNotSurviveReturn()
    {
        var state = new HidInputState();
        Assert.Equal(0, state.WheelSteps(60));
        Assert.Equal(1, state.WheelSteps(60));
        Assert.Equal(0, state.WheelSteps(-60));
        Assert.Equal(-1, state.WheelSteps(-60));
        Assert.Equal(0, state.WheelSteps(60));
        state.ReleaseAll();
        Assert.Equal(0, state.WheelSteps(60));
    }

    [Fact]
    public void InvalidMouseReportDoesNotChangeHeldButtons()
    {
        var state = new HidInputState();
        state.UpdateMouse(0, 0, 0, 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => state.UpdateMouse(128, 0, 0, 2));
        Assert.Equal((byte)1, state.MouseButtons);
    }
}
