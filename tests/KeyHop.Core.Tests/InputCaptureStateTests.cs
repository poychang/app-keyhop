using Xunit;

namespace KeyHop.Core.Tests;

public sealed class InputCaptureStateTests
{
    [Fact]
    public void EntryWaitsForShortcutAndLocalMouseButtonReleases()
    {
        var state = new InputCaptureState();
        Assert.False(state.Button(1, true, false).Suppress);
        Assert.False(state.Key(0xA2, 0x1D, false, true, false).Suppress);
        Assert.False(state.Key(0xA4, 0x38, false, true, false).Suppress);
        Assert.True(state.Key(0x78, 0x43, false, true, false).Suppress);
        Assert.False(state.TakeEntryRequest());
        Assert.True(state.Key(0x78, 0x43, false, false, false).Suppress);
        Assert.False(state.Key(0xA2, 0x1D, false, false, false).Suppress);
        Assert.False(state.Key(0xA4, 0x38, false, false, false).Suppress);
        Assert.False(state.TakeEntryRequest());
        Assert.False(state.Button(1, false, false).Suppress);
        Assert.True(state.TakeEntryRequest());
        Assert.False(state.TakeEntryRequest());
        Assert.True(state.PrepareEntry());
    }

    [Fact]
    public void Configured_shortcuts_replace_the_defaults()
    {
        var state = new InputCaptureState();
        state.SetShortcuts(new(5, 6));
        state.Key(0xA2, 0x1D, false, true, false);
        state.Key(0xA4, 0x38, false, true, false);
        Assert.False(state.Key(0x78, 0x43, false, true, false).Suppress);
        Assert.True(state.Key(0x74, 0x3F, false, true, false).Suppress);
        Assert.Equal(InputControlAction.ForceReturn, state.Key(0x75, 0x40, false, true, true).Action);
        Assert.Throws<ArgumentException>(() => state.SetShortcuts(new(4, 4)));
    }

    [Fact]
    public void ForceReturnDoesNotReplayRemoteHeldKeysOrButtonUpsLocally()
    {
        var state = new InputCaptureState();
        state.Key(0x41, 0x1E, false, true, true);
        state.Button(1, true, true);
        state.Key(0xA2, 0x1D, false, true, true);
        state.Key(0xA4, 0x38, false, true, true);
        Assert.Equal(InputControlAction.ForceReturn, state.Key(0x79, 0x44, false, true, true).Action);

        Assert.True(state.Key(0x41, 0x1E, false, true, false).Suppress);
        Assert.True(state.Key(0x41, 0x1E, false, false, false).Suppress);
        Assert.True(state.Button(1, false, false).Suppress);
        Assert.True(state.Key(0xA2, 0x1D, false, false, false).Suppress);
        Assert.True(state.Key(0xA4, 0x38, false, false, false).Suppress);
        Assert.True(state.Key(0x79, 0x44, false, false, false).Suppress);
        Assert.False(state.Key(0x41, 0x1E, false, true, false).Suppress);
        Assert.False(state.TakeEntryRequest());
    }

    [Fact]
    public void ReconnectionDoesNotReenterAndNewLocalKeysAreNotSuppressed()
    {
        var state = new InputCaptureState();
        state.Key(0x41, 0x1E, false, true, true);
        Assert.False(state.Key(0x42, 0x30, false, true, false).Suppress);
        Assert.True(state.Key(0x41, 0x1E, false, false, false).Suppress);
        Assert.False(state.TakeEntryRequest());
        Assert.False(state.PrepareEntry());
    }

    [Fact]
    public void ShortcutRepeatDoesNotToggleTwiceAndForceReturnCancelsPendingEntry()
    {
        var state = new InputCaptureState();
        state.Key(0xA2, 0x1D, false, true, false);
        state.Key(0xA4, 0x38, false, true, false);
        state.Key(0x78, 0x43, false, true, false);
        Assert.Equal(InputControlAction.None, state.Key(0x78, 0x43, false, true, false).Action);
        Assert.Equal(InputControlAction.ForceReturn, state.Key(0x79, 0x44, false, true, false).Action);
        state.Key(0x78, 0x43, false, false, false);
        state.Key(0x79, 0x44, false, false, false);
        state.Key(0xA2, 0x1D, false, false, false);
        state.Key(0xA4, 0x38, false, false, false);
        Assert.False(state.TakeEntryRequest());
    }

    [Fact]
    public void BackAndForwardButtonsStayRemoteAndAreNotReplayedLocally()
    {
        var state = new InputCaptureState();
        var back = state.Button(8, true, true);
        Assert.True(back.Suppress);
        Assert.True(back.SendReport);
        Assert.Equal(8, back.Buttons);
        Assert.Equal(24, state.Button(16, true, true).Buttons);
        Assert.Equal(16, state.Button(8, false, true).Buttons);

        Assert.True(state.Button(16, false, false).Suppress);
        Assert.False(state.Button(8, true, false).Suppress);
        Assert.False(state.Button(8, false, false).Suppress);
        Assert.True(state.PrepareEntry());
    }

    [Fact]
    public void EdgeEntryRequestRequiresLocalDestinationAndReleasedInputs()
    {
        var state = new InputCaptureState();
        state.Button(1, true, false);

        Assert.False(state.RequestEntry(remote: false));
        Assert.False(state.TakeEntryRequest());

        state.Button(1, false, false);
        Assert.False(state.RequestEntry(remote: true));
        Assert.False(state.TakeEntryRequest());

        Assert.True(state.RequestEntry(remote: false));
        Assert.True(state.TakeEntryRequest());
        Assert.False(state.TakeEntryRequest());
    }

    [Fact]
    public void UnsupportedKeyAndSecureAttentionRequestLocalReturn()
    {
        var state = new InputCaptureState();
        Assert.Equal(InputControlAction.Unsupported, state.Key(0xAF, 0, false, true, true).Action);
        state.Key(0xA2, 0x1D, false, true, true);
        state.Key(0xA4, 0x38, false, true, true);
        var secureAttention = state.Key(0x2E, 0x53, true, true, true);
        Assert.Equal(InputControlAction.SecureAttention, secureAttention.Action);
        Assert.False(secureAttention.Suppress);
    }
}
