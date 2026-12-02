namespace KeyHop.Core;

public static class HidReports
{
    public const byte KeyboardReportId = 1;
    public const byte MouseReportId = 2;
    public const byte MouseButtonMask = 0x1F;

    // HOGP carries the report ID in the Report Reference descriptor, not the payload.
    public static ReadOnlySpan<byte> ReportMap =>
    [
        0x05, 0x01,       // Generic Desktop
        0x09, 0x06,       // Keyboard
        0xA1, 0x01,
        0x85, KeyboardReportId,
        0x05, 0x07,
        0x19, 0xE0, 0x29, 0xE7,
        0x15, 0x00, 0x25, 0x01,
        0x75, 0x01, 0x95, 0x08,
        0x81, 0x02,       // Eight modifier bits
        0x75, 0x08, 0x95, 0x01,
        0x81, 0x01,       // Reserved byte
        0x19, 0x00, 0x29, 0x65,
        0x15, 0x00, 0x25, 0x65,
        0x75, 0x08, 0x95, 0x06,
        0x81, 0x00,       // Six key usages
        0x05, 0x08,
        0x19, 0x01, 0x29, 0x05,
        0x15, 0x00, 0x25, 0x01,
        0x75, 0x01, 0x95, 0x05,
        0x91, 0x02,       // Keyboard LEDs
        0x75, 0x03, 0x95, 0x01,
        0x91, 0x01,
        0xC0,
        0x05, 0x01,
        0x09, 0x02,       // Mouse
        0xA1, 0x01,
        0x85, MouseReportId,
        0x09, 0x01,
        0xA1, 0x00,
        0x05, 0x09,
        0x19, 0x01, 0x29, 0x05,
        0x15, 0x00, 0x25, 0x01,
        0x75, 0x01, 0x95, 0x05,
        // Buttons 4-5 replaced padding bits, so hosts with the older cached map still parse four bytes.
        0x81, 0x02,       // Left, right, middle, back, forward buttons
        0x75, 0x03, 0x95, 0x01,
        0x81, 0x01,
        0x05, 0x01,
        0x09, 0x30, 0x09, 0x31, 0x09, 0x38,
        0x15, 0x81, 0x25, 0x7F,
        0x75, 0x08, 0x95, 0x03,
        0x81, 0x06,       // Relative X, Y, wheel
        0xC0, 0xC0
    ];

    public static byte[] Keyboard(byte modifiers = 0, params ReadOnlySpan<byte> keys)
    {
        if (keys.Length > 6)
            throw new ArgumentException("At most six non-modifier keys are supported.", nameof(keys));

        byte[] report = new byte[8];
        report[0] = modifiers;
        for (int index = 0; index < keys.Length; index++)
        {
            byte key = keys[index];
            if (key is < 0x04 or > 0x65 || keys[..index].Contains(key))
                throw new ArgumentException("Key usages must be unique and between 0x04 and 0x65.", nameof(keys));
            report[index + 2] = key;
        }
        return report;
    }

    public static byte[] KeyboardRollover(byte modifiers = 0) =>
        [modifiers, 0, 1, 1, 1, 1, 1, 1];

    public static byte[] Mouse(int x = 0, int y = 0, int wheel = 0, byte buttons = 0)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(buttons, MouseButtonMask);
        ValidateAxis(x, nameof(x));
        ValidateAxis(y, nameof(y));
        ValidateAxis(wheel, nameof(wheel));
        return [buttons, unchecked((byte)x), unchecked((byte)y), unchecked((byte)wheel)];
    }

    private static void ValidateAxis(int value, string name)
    {
        if (value is < -127 or > 127)
            throw new ArgumentOutOfRangeException(name, "Relative movement must be between -127 and 127.");
    }
}
