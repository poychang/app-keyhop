namespace KeyHop.Core;

public enum InputControlAction
{
    None,
    Return,
    ForceReturn,
    Unsupported,
    SecureAttention
}

public readonly record struct KeyRouting(bool Suppress, InputControlAction Action, byte[]? Report = null);
public readonly record struct ButtonRouting(bool Suppress, bool SendReport, byte Buttons);

public sealed class InputCaptureState
{
    private readonly Dictionary<int, int> _down = [];
    private readonly HashSet<int> _remoteKeys = [];
    private readonly HashSet<int> _shortcutKeys = [];
    private readonly HidInputState _hid = new();
    private byte _physicalButtons;
    private byte _remoteButtons;
    private bool _entryPending;
    private bool _wasRemote;
    private int _shortcuts = Pack(ShortcutSettings.Default);

    public bool AllReleased => _down.Count == 0 && _physicalButtons == 0;
    public byte RemoteButtons => _hid.MouseButtons;
    public ShortcutSettings Shortcuts => Unpack(Volatile.Read(ref _shortcuts));

    // Called from the settings thread while the hook thread reads it, so both keys travel in one int.
    public void SetShortcuts(ShortcutSettings shortcuts)
    {
        if (shortcuts.Validate() is { } error)
            throw new ArgumentException(error, nameof(shortcuts));
        Volatile.Write(ref _shortcuts, Pack(shortcuts));
    }

    private static int Pack(ShortcutSettings value) => (value.ToggleFunctionKey << 8) | value.ReturnFunctionKey;
    private static ShortcutSettings Unpack(int value) => new(value >> 8, value & 0xFF);

    public KeyRouting Key(int virtualKey, int scanCode, bool extended, bool isDown, bool remote)
    {
        ObserveDestination(remote);
        int identity = HidInputState.KeyIdentity(virtualKey, scanCode, extended);
        bool firstDown = isDown && !_down.ContainsKey(identity);
        if (isDown)
            _down[identity] = virtualKey;
        else
            _down.Remove(identity);

        bool control = _down.Values.Any(key => key is 0x11 or 0xA2 or 0xA3);
        bool alt = _down.Values.Any(key => key is 0x12 or 0xA4 or 0xA5);
        var shortcuts = Shortcuts;
        bool isReturnKey = virtualKey == shortcuts.ReturnVirtualKey;
        if (firstDown && control && alt && (virtualKey == shortcuts.ToggleVirtualKey || isReturnKey))
        {
            _shortcutKeys.Add(identity);
            if (isReturnKey || remote)
            {
                _entryPending = false;
                _hid.ReleaseAll();
                return new(true, isReturnKey ? InputControlAction.ForceReturn : InputControlAction.Return);
            }
            _entryPending = true;
            return new(true, InputControlAction.None);
        }
        if (_shortcutKeys.Contains(identity))
        {
            if (!isDown)
                _shortcutKeys.Remove(identity);
            return new(true, InputControlAction.None);
        }
        if (remote && isDown && control && alt && virtualKey == 0x2E)
        {
            _entryPending = false;
            return new(false, InputControlAction.SecureAttention);
        }
        if (!remote)
        {
            bool owned = _remoteKeys.Contains(identity);
            if (!isDown)
                _remoteKeys.Remove(identity);
            return new(owned, InputControlAction.None);
        }

        if (!_hid.TryUpdateKey(virtualKey, scanCode, extended, isDown, out var report))
            return new(false, InputControlAction.Unsupported);
        if (isDown)
            _remoteKeys.Add(identity);
        else
            _remoteKeys.Remove(identity);
        return new(true, InputControlAction.None, report);
    }

    public ButtonRouting Button(byte button, bool isDown, bool remote)
    {
        if (button is not (1 or 2 or 4 or 8 or 16))
            throw new ArgumentOutOfRangeException(nameof(button));
        ObserveDestination(remote);
        _physicalButtons = isDown ? (byte)(_physicalButtons | button) : (byte)(_physicalButtons & ~button);
        if (!remote)
        {
            bool owned = (_remoteButtons & button) != 0;
            if (!isDown)
                _remoteButtons &= (byte)~button;
            return new(owned, false, 0);
        }
        _remoteButtons = isDown ? (byte)(_remoteButtons | button) : (byte)(_remoteButtons & ~button);
        _hid.UpdateMouse(0, 0, 0, _remoteButtons);
        return new(true, true, _remoteButtons);
    }

    public int WheelSteps(short delta) => _hid.WheelSteps(delta);

    public bool RequestEntry(bool remote)
    {
        ObserveDestination(remote);
        if (remote || !AllReleased)
            return false;
        _entryPending = true;
        return true;
    }

    public bool TakeEntryRequest()
    {
        if (!_entryPending || !AllReleased)
            return false;
        _entryPending = false;
        return true;
    }

    public bool PrepareEntry()
    {
        _entryPending = false;
        if (!AllReleased)
            return false;
        _remoteKeys.Clear();
        _remoteButtons = 0;
        _hid.ReleaseAll();
        return true;
    }

    public void CancelEntry() => _entryPending = false;

    private void ObserveDestination(bool remote)
    {
        if (_wasRemote && !remote)
            _hid.ReleaseAll();
        _wasRemote = remote;
    }
}
