using Xunit;

namespace KeyHop.Core.Tests;

public sealed class MouseTestReportsTests
{
    [Theory]
    [InlineData(300, 300)]
    [InlineData(-301, 47)]
    [InlineData(1, -1)]
    [InlineData(0, 2000)]
    [InlineData(-2000, 0)]
    public void MovementPreservesTheRequestedDeltaWithoutReturningOrClicking(int x, int y)
    {
        byte[][] reports = MouseTestReports.Move(x, y);

        Assert.InRange(reports.Length, 1, 100);
        Assert.Equal(x, reports.Sum(report => (int)unchecked((sbyte)report[1])));
        Assert.Equal(y, reports.Sum(report => (int)unchecked((sbyte)report[2])));
        foreach (byte[] report in reports)
        {
            Assert.Equal(4, report.Length);
            Assert.Equal(0, report[0]);
            Assert.Equal(0, report[3]);
            for (int axis = 1; axis <= 2; axis++)
            {
                int delta = unchecked((sbyte)report[axis]);
                Assert.InRange(delta, -20, 20);
                Assert.True(delta == 0 || Math.Sign(delta) == Math.Sign(axis == 1 ? x : y));
            }
        }
    }

    [Theory]
    [InlineData(-2001, 0)]
    [InlineData(0, 2001)]
    [InlineData(int.MinValue, 0)]
    [InlineData(0, int.MaxValue)]
    [InlineData(0, 0)]
    public void MovementRejectsUnboundedOrEmptyTests(int x, int y)
    {
        Assert.ThrowsAny<ArgumentException>(() => MouseTestReports.Move(x, y));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(-5)]
    [InlineData(20)]
    public void WheelPreservesStepsWithoutMovingOrClicking(int steps)
    {
        byte[][] reports = MouseTestReports.Wheel(steps);

        Assert.Equal(Math.Abs(steps), reports.Length);
        Assert.All(reports, report => Assert.Equal(
            new byte[] { 0, 0, 0, unchecked((byte)Math.Sign(steps)) }, report));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-21)]
    [InlineData(21)]
    public void WheelRejectsUnboundedOrEmptyTests(int steps)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MouseTestReports.Wheel(steps));
    }
}
