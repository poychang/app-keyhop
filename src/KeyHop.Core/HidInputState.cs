namespace KeyHop.Core;

public enum InputDestination
{
    Windows,
    Receiver
}

public sealed class InputHandoff
{
    public InputDestination Destination { get; private set; }

    public bool TryEnterRemote(ReceiverState receiverState)
    {
        if (receiverState != ReceiverState.Ready)
        {
            ReturnToWindows();
            return false;
        }

        Destination = InputDestination.Receiver;
        return true;
    }

    public bool ReturnToWindows()
    {
        bool wasRemote = Destination == InputDestination.Receiver;
        Destination = InputDestination.Windows;
        return wasRemote;
    }

    public bool ObserveReceiverState(ReceiverState receiverState) =>
        receiverState == ReceiverState.Ready ? false : ReturnToWindows();
}

public sealed class HidInputState
{
    private readonly HashSet<byte> _modifiers = [];
    private readonly HashSet<byte> _keys = [];
    private readonly Dictionary<int, byte> _pressed = [];
    private byte _mouseButtons;
    private int _wheelRemainder;

    public byte MouseButtons => _mouseButtons;

    public int WheelSteps(short delta)
    {
        int accumulated = _wheelRemainder + delta;
        _wheelRemainder = accumulated % 120;
        return accumulated / 120;
    }

    public byte[]? UpdateKey(int virtualKey, int scanCode, bool extended, bool isDown)
    {
        TryUpdateKey(virtualKey, scanCode, extended, isDown, out var report);
        return report;
    }

    public bool TryUpdateKey(int virtualKey, int scanCode, bool extended, bool isDown, out byte[]? report)
    {
        report = null;
        int identity = KeyIdentity(virtualKey, scanCode, extended);
        byte usage;
        if (isDown)
        {
            if (_pressed.ContainsKey(identity))
                return true;
            if (!TryMapKey(virtualKey, scanCode, extended, out usage))
                return false;
            _pressed.Add(identity, usage);
        }
        else if (!_pressed.Remove(identity, out usage))
        {
            return TryMapKey(virtualKey, scanCode, extended, out _);
        }

        HashSet<byte> state = usage is >= 0xE0 and <= 0xE7 ? _modifiers : _keys;
        bool changed = isDown ? state.Add(usage) : !_pressed.ContainsValue(usage) && state.Remove(usage);
        if (changed)
            report = CreateKeyboardReport();
        return true;
    }

    public byte[] UpdateMouse(int x, int y, int wheel, byte buttons)
    {
        byte[] report = HidReports.Mouse(x, y, wheel, buttons);
        _mouseButtons = buttons;
        return report;
    }

    public (byte[] Keyboard, byte[] Mouse) ReleaseAll()
    {
        _modifiers.Clear();
        _keys.Clear();
        _pressed.Clear();
        _mouseButtons = 0;
        _wheelRemainder = 0;
        return (HidReports.Keyboard(), HidReports.Mouse());
    }

    private byte[] CreateKeyboardReport()
    {
        byte modifiers = 0;
        foreach (byte usage in _modifiers)
            modifiers |= (byte)(1 << (usage - 0xE0));

        if (_keys.Count > 6)
            return HidReports.KeyboardRollover(modifiers);

        byte[] keys = _keys.Order().ToArray();
        return HidReports.Keyboard(modifiers, keys);
    }

    internal static int KeyIdentity(int virtualKey, int scanCode, bool extended) =>
        scanCode == 0 ? virtualKey | 0x20000 : scanCode | (extended ? 0x10000 : 0);

    private static bool TryMapKey(int virtualKey, int scanCode, bool extended, out byte usage)
    {
        usage = 0;

        if (virtualKey is >= 0x41 and <= 0x5A)
        {
            usage = (byte)(virtualKey - 0x41 + 0x04);
            return true;
        }
        if (virtualKey is >= 0x31 and <= 0x39)
        {
            usage = (byte)(virtualKey - 0x31 + 0x1E);
            return true;
        }
        if (virtualKey == 0x30)
        {
            usage = 0x27;
            return true;
        }
        if (virtualKey is >= 0x70 and <= 0x7B)
        {
            usage = (byte)(virtualKey - 0x70 + 0x3A);
            return true;
        }
        if (virtualKey is >= 0x60 and <= 0x69)
        {
            usage = virtualKey == 0x60 ? (byte)0x62 : (byte)(virtualKey - 0x60 + 0x58);
            return true;
        }

        usage = virtualKey switch
        {
            0x08 => 0x2A, // Backspace
            0x09 => 0x2B, // Tab
            0x0D when extended => 0x58, // Keypad Enter
            0x0D => 0x28, // Enter
            0x1B => 0x29, // Escape
            0x20 => 0x2C, // Space
            0x14 => 0x39, // Caps Lock
            0x13 => 0x48, // Pause
            0x21 => 0x4B, // Page Up
            0x22 => 0x4E, // Page Down
            0x23 => 0x4D, // End
            0x24 => 0x4A, // Home
            0x25 => 0x50, // Left
            0x26 => 0x52, // Up
            0x27 => 0x4F, // Right
            0x28 => 0x51, // Down
            0x2C => 0x46, // Print Screen
            0x2D => 0x49, // Insert
            0x2E => 0x4C, // Delete
            0x5B => 0xE3, // Left GUI
            0x5C => 0xE7, // Right GUI
            0x5D => 0x65, // Application
            0x6A => 0x55, // Keypad *
            0x6B => 0x57, // Keypad +
            0x6D => 0x56, // Keypad -
            0x6E => 0x63, // Keypad .
            0x6F => 0x54, // Keypad /
            0x90 => 0x53, // Num Lock
            0x91 => 0x47, // Scroll Lock
            0xBA => 0x33, // ;
            0xBB => 0x2E, // =
            0xBC => 0x36, // ,
            0xBD => 0x2D, // -
            0xBE => 0x37, // .
            0xBF => 0x38, // /
            0xC0 => 0x35, // `
            0xDB => 0x2F, // [
            0xDC => 0x31, // \
            0xDD => 0x30, // ]
            0xDE => 0x34, // '
            0xE2 => 0x64, // Non-US backslash
            _ => 0
        };
        if (usage != 0)
            return true;

        usage = virtualKey switch
        {
            0x10 => scanCode == 0x36 ? (byte)0xE5 : (byte)0xE1, // Shift
            0x11 => extended ? (byte)0xE4 : (byte)0xE0, // Control
            0x12 => extended ? (byte)0xE6 : (byte)0xE2, // Alt
            0xA0 => 0xE1, // Left Shift
            0xA1 => 0xE5, // Right Shift
            0xA2 => 0xE0, // Left Control
            0xA3 => 0xE4, // Right Control
            0xA4 => 0xE2, // Left Alt
            0xA5 => 0xE6, // Right Alt
            _ => 0
        };
        return usage != 0;
    }
}
