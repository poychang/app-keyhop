namespace KeyHop.Core;

public enum InputReportKind
{
    Keyboard,
    Mouse
}

public readonly record struct InputReport(InputReportKind Kind, byte[] Data, bool Positioning = false);

public sealed class InputReportBuffer
{
    public const int Capacity = 128;
    private const int MaximumPendingMovement = 32767;
    private readonly LinkedList<PendingReport> _reports = [];
    private byte _buttons;

    public bool TryAddKeyboard(byte[] report, long timestamp)
    {
        if (report.Length != 8)
            throw new ArgumentException("Expected an eight-byte keyboard report.", nameof(report));
        if (_reports.Count == Capacity)
            return false;
        _reports.AddLast(new PendingReport(timestamp) { Keyboard = report.ToArray() });
        return true;
    }

    public bool TryAddMouse(int x, int y, int wheel, byte buttons, long timestamp)
        => TryAddMouse(x, y, wheel, buttons, timestamp, out _);

    public bool TryAddMouse(int x, int y, int wheel, byte buttons, long timestamp, out bool coalesced)
    {
        coalesced = false;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(buttons, HidReports.MouseButtonMask);
        if (!InRange(x) || !InRange(y) || !InRange(wheel))
            return false;
        bool moving = buttons == _buttons && wheel == 0 && (x != 0 || y != 0);
        if (moving && _reports.Last?.Value is { Moving: true } last && last.Buttons == buttons)
        {
            long totalX = (long)last.X + x;
            long totalY = (long)last.Y + y;
            if (!InRange(totalX) || !InRange(totalY))
                return false;
            last.X = (int)totalX;
            last.Y = (int)totalY;
            coalesced = true;
            return true;
        }
        if (_reports.Count == Capacity)
            return false;
        _reports.AddLast(new PendingReport(timestamp) { X = x, Y = y, Wheel = wheel, Buttons = buttons, Moving = moving });
        _buttons = buttons;
        return true;
    }

    // A positioning jump is never merged with later movement, so user motion cannot cancel it.
    public bool TryAddJump(int x, int y, long timestamp)
    {
        if (!InRange(x) || !InRange(y) || (x == 0 && y == 0) || _reports.Count == Capacity)
            return false;
        _reports.AddLast(new PendingReport(timestamp) { X = x, Y = y, Buttons = _buttons, Jump = true });
        return true;
    }

    public bool TryRead(out InputReport report, out long timestamp)
    {
        if (_reports.First is not { Value: var pending })
        {
            report = default;
            timestamp = 0;
            return false;
        }
        timestamp = pending.Timestamp;
        if (pending.Keyboard is { } keyboard)
        {
            report = new(InputReportKind.Keyboard, keyboard);
            _reports.RemoveFirst();
        }
        else
        {
            int x = Math.Clamp(pending.X, -127, 127);
            int y = Math.Clamp(pending.Y, -127, 127);
            int wheel = Math.Clamp(pending.Wheel, -127, 127);
            report = new(InputReportKind.Mouse, HidReports.Mouse(x, y, wheel, pending.Buttons), pending.Jump);
            pending.X -= x;
            pending.Y -= y;
            pending.Wheel -= wheel;
            if (pending.X == 0 && pending.Y == 0 && pending.Wheel == 0)
                _reports.RemoveFirst();
        }
        return true;
    }

    public void Clear()
    {
        _reports.Clear();
        _buttons = 0;
    }

    private static bool InRange(long value) => value is >= -MaximumPendingMovement and <= MaximumPendingMovement;

    private sealed class PendingReport(long timestamp)
    {
        public long Timestamp { get; } = timestamp;
        public byte[]? Keyboard { get; init; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Wheel { get; set; }
        public byte Buttons { get; init; }
        public bool Moving { get; init; }
        public bool Jump { get; init; }
    }
}
