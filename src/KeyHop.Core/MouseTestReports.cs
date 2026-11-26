namespace KeyHop.Core;

public static class MouseTestReports
{
    public const int MaximumMovement = 2000;
    public const int MaximumWheelSteps = 20;
    private const int MovementPerReport = 20;

    public static byte[][] Move(int x, int y)
    {
        if (x is < -MaximumMovement or > MaximumMovement)
            throw new ArgumentOutOfRangeException(nameof(x));
        if (y is < -MaximumMovement or > MaximumMovement)
            throw new ArgumentOutOfRangeException(nameof(y));
        if (x == 0 && y == 0)
            throw new ArgumentException("A movement test must have a nonzero displacement.");

        int count = (Math.Max(Math.Abs(x), Math.Abs(y)) + MovementPerReport - 1) / MovementPerReport;
        byte[][] reports = new byte[count][];
        for (int index = 0; index < count; index++)
        {
            int dx = Math.Clamp(x, -MovementPerReport, MovementPerReport);
            int dy = Math.Clamp(y, -MovementPerReport, MovementPerReport);
            reports[index] = HidReports.Mouse(dx, dy);
            x -= dx;
            y -= dy;
        }
        return reports;
    }

    public static byte[][] Wheel(int steps)
    {
        if (steps is < -MaximumWheelSteps or > MaximumWheelSteps or 0)
            throw new ArgumentOutOfRangeException(nameof(steps));

        byte[][] reports = new byte[Math.Abs(steps)][];
        for (int index = 0; index < reports.Length; index++)
            reports[index] = HidReports.Mouse(wheel: Math.Sign(steps));
        return reports;
    }
}
