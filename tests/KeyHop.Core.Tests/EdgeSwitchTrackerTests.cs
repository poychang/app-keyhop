using KeyHop.Core;
using Xunit;

namespace KeyHop.Core.Tests;

public sealed class EdgeSwitchTrackerTests
{
    [Theory]
    [InlineData(InputEdge.Left, 0, 50, -47, 0, -1, 0)]
    [InlineData(InputEdge.Right, 99, 50, 47, 0, 1, 0)]
    public void LocalEntryRequiresSustainedMovementIntoSelectedEdge(
        InputEdge edge, int cursorX, int cursorY, int firstX, int firstY, int secondX, int secondY)
    {
        var tracker = new EdgeSwitchTracker();

        Assert.False(tracker.ObserveLocal(firstX, firstY, cursorX, cursorY, 0, 100, edge));
        Assert.True(tracker.ObserveLocal(secondX, secondY, cursorX, cursorY, 0, 100, edge));
    }

    [Theory]
    [InlineData(InputEdge.Left, -1920, 3840, -1920, -1)]
    [InlineData(InputEdge.Right, -1920, 3840, 1919, 1)]
    [InlineData(InputEdge.Left, 0, 100, 2, -1)]
    [InlineData(InputEdge.Right, 0, 100, 97, 1)]
    public void VirtualDesktopBoundsAndToleranceDefineOutermostEdges(
        InputEdge edge, int left, int width, int cursorX, int sign)
    {
        var tracker = new EdgeSwitchTracker();

        Assert.False(tracker.ObserveLocal(sign * 47, 0, cursorX, 50, left, left + width, edge));
        Assert.True(tracker.ObserveLocal(sign, 0, cursorX, 50, left, left + width, edge));
        Assert.Equal(1, tracker.Diagnostics.Entries);
        Assert.Equal(2, tracker.Diagnostics.OutwardEdgeEvents);
    }

    [Theory]
    [InlineData(InputEdge.Left, 3, -1)]
    [InlineData(InputEdge.Right, 96, 1)]
    [InlineData(InputEdge.Right, -100, 1)]
    public void CursorAwayFromOutermostEdgeNeverEnters(InputEdge edge, int cursorX, int sign)
    {
        var tracker = new EdgeSwitchTracker();

        for (int i = 0; i < 10; i++)
            Assert.False(tracker.ObserveLocal(sign * 47, 0, cursorX, 50, 0, 100, edge));
        Assert.Equal(10, tracker.Diagnostics.OutwardEvents);
        Assert.Equal(0, tracker.Diagnostics.OutwardEdgeEvents);
    }

    [Fact]
    public void DiagnosticsCountCursorJumpsWithoutStoringPositions()
    {
        var tracker = new EdgeSwitchTracker();

        tracker.ObserveLocal(10, 0, 99, 50, 0, 3840, InputEdge.Right);
        tracker.ObserveLocal(10, 0, 3839, 50, 0, 3840, InputEdge.Right);
        tracker.ObserveLocal(10, 0, 0, 50, 0, 3840, InputEdge.Right);

        Assert.Equal(3, tracker.Diagnostics.RawEvents);
        Assert.Equal(2, tracker.Diagnostics.CursorJumps);
        Assert.Equal(0, tracker.Diagnostics.ClosestEdgeDistance);
        Assert.Equal(3840, tracker.Diagnostics.VirtualRight);
        tracker.ResetDiagnostics();
        Assert.Equal(0, tracker.Diagnostics.RawEvents);
        Assert.Null(tracker.Diagnostics.ClosestEdgeDistance);
    }

    [Fact]
    public void DiagnosticsSeparateInwardAndLateralResetsAtTheEdge()
    {
        var tracker = new EdgeSwitchTracker();

        tracker.ObserveLocal(10, 0, 99, 50, 0, 100, InputEdge.Right);
        tracker.ObserveLocal(-1, 0, 99, 50, 0, 100, InputEdge.Right);
        tracker.ObserveLocal(10, 100, 99, 50, 0, 100, InputEdge.Right);
        tracker.ObserveLocal(10, 100, 99, 50, 0, 100, InputEdge.Right);
        tracker.ObserveLocal(10, 0, 90, 50, 0, 100, InputEdge.Right);

        var d = tracker.Diagnostics;
        Assert.Equal(1, d.InwardResets);
        Assert.Equal(1, d.LateralResets);
        Assert.Equal(0, d.ClosestEdgeDistance);
    }

    [Fact]
    public void TouchingEdgeOrMovingAlongItDoesNotEnter()
    {
        var tracker = new EdgeSwitchTracker();

        Assert.False(tracker.ObserveLocal(0, 0, 0, 50, 0, 100, InputEdge.Left));
        Assert.False(tracker.ObserveLocal(-20, 0, 3, 50, 0, 100, InputEdge.Left));
        Assert.False(tracker.ObserveLocal(-47, 0, 0, 50, 0, 100, InputEdge.Left));
        Assert.False(tracker.ObserveLocal(1, 0, 0, 50, 0, 100, InputEdge.Left));
        Assert.False(tracker.ObserveLocal(-47, 0, 0, 50, 0, 100, InputEdge.Left));
        Assert.True(tracker.ObserveLocal(-1, 0, 0, 50, 0, 100, InputEdge.Left));
    }

    [Fact]
    public void AutoModeEntersThroughWhicheverOutermostEdgeIsPushed()
    {
        var tracker = new EdgeSwitchTracker();

        Assert.Null(tracker.ObserveLocalAuto(-47, 0, 0, 50, 0, 100));
        Assert.Equal(InputEdge.Left, tracker.ObserveLocalAuto(-1, 0, 0, 50, 0, 100));
        Assert.Null(tracker.ObserveLocalAuto(47, 0, 99, 50, 0, 100));
        Assert.Equal(InputEdge.Right, tracker.ObserveLocalAuto(1, 0, 99, 50, 0, 100));
    }

    [Fact]
    public void AutoModeDoesNotCarryAPushAcrossEdgesOrIntoTheDesktopInterior()
    {
        var tracker = new EdgeSwitchTracker();

        Assert.Null(tracker.ObserveLocalAuto(-47, 0, 0, 50, 0, 100));
        Assert.Null(tracker.ObserveLocalAuto(1, 0, 99, 50, 0, 100));
        Assert.Null(tracker.ObserveLocalAuto(-47, 0, 0, 50, 0, 100));
        Assert.Null(tracker.ObserveLocalAuto(5, 0, 50, 50, 0, 100));
        Assert.Null(tracker.ObserveLocalAuto(-1, 0, 0, 50, 0, 100));
    }

    [Fact]
    public void AutoModeInwardMoveAtAnEdgeResetsThatEdgesPush()
    {
        var tracker = new EdgeSwitchTracker();

        Assert.Null(tracker.ObserveLocalAuto(-47, 0, 0, 50, 0, 100));
        Assert.Null(tracker.ObserveLocalAuto(1, 0, 0, 50, 0, 100));
        Assert.Null(tracker.ObserveLocalAuto(-1, 0, 0, 50, 0, 100));
    }

    [Theory]
    [InlineData(InputEdge.Left, 0, 50, -10, 0, 0, 1)]
    [InlineData(InputEdge.Right, 99, 50, 10, 0, 0, -1)]
    public void PerpendicularJitterDoesNotDiscardOutwardPush(
        InputEdge edge, int cursorX, int cursorY, int outX, int outY, int jitterX, int jitterY)
    {
        var tracker = new EdgeSwitchTracker();
        bool entered = false;

        for (int i = 0; i < 10 && !entered; i++)
        {
            Assert.False(tracker.ObserveLocal(jitterX, jitterY, cursorX, cursorY, 0, 100, edge));
            entered = tracker.ObserveLocal(outX, outY, cursorX, cursorY, 0, 100, edge);
        }

        Assert.True(entered);
    }

    [Fact]
    public void SlidingAlongEdgeWithSmallOutwardDriftDoesNotEnter()
    {
        var tracker = new EdgeSwitchTracker();

        for (int i = 0; i < 200; i++)
            Assert.False(tracker.ObserveLocal(-1, 5, 0, 50, 0, 100, InputEdge.Left));
    }

    [Fact]
    public void PushDiagonallyIntoEdgeEnters()
    {
        var tracker = new EdgeSwitchTracker();

        Assert.False(tracker.ObserveLocal(10, 10, 99, 50, 0, 100, InputEdge.Right));
        Assert.False(tracker.ObserveLocal(10, -10, 99, 50, 0, 100, InputEdge.Right));
        Assert.False(tracker.ObserveLocal(10, 10, 99, 50, 0, 100, InputEdge.Right));
        Assert.False(tracker.ObserveLocal(10, -10, 99, 50, 0, 100, InputEdge.Right));
        Assert.True(tracker.ObserveLocal(10, 10, 99, 50, 0, 100, InputEdge.Right));
    }

    [Theory]
    [InlineData(InputEdge.Left, 1, 0)]
    [InlineData(InputEdge.Right, -1, 0)]
    public void RemoteReturnUsesOppositeEdgeAndRequiresSustainedPush(
        InputEdge enteredEdge, int outwardX, int outwardY)
    {
        var tracker = new EdgeSwitchTracker();
        tracker.EnterRemote(enteredEdge, 100, 100, 50, 50);

        Assert.False(tracker.ObserveRemote(outwardX * 47, outwardY * 47));
        Assert.True(tracker.ObserveRemote(outwardX, outwardY));
        Assert.False(tracker.ObserveRemote(outwardX, outwardY));
    }

    [Fact]
    public void RemoteBoundaryMustBeReachedBeforeOutwardMovementCounts()
    {
        var tracker = new EdgeSwitchTracker();
        tracker.EnterRemote(InputEdge.Left, 100, 100, 50, 50);

        Assert.False(tracker.ObserveRemote(-100, 0));
        Assert.False(tracker.ObserveRemote(51, 0));
        Assert.False(tracker.ObserveRemote(47, 0));
        Assert.False(tracker.ObserveRemote(1, 0));
        Assert.True(tracker.ObserveRemote(EdgeSwitchTracker.RequiredPushDistance, 0));
    }

    [Theory]
    [InlineData(InputEdge.Left, 1)]
    [InlineData(InputEdge.Right, -1)]
    public void EntryPathSlidesToTheSideAndOnlyShiftsVertically(InputEdge entered, int side)
    {
        const int S = EdgeSwitchTracker.EntrySidePush;

        Assert.Equal([(side * S, 0), (0, 150)], EdgeSwitchTracker.EntryPath(entered, 450, 300, 600));
        Assert.Equal([(side * S, 0), (0, -150)], EdgeSwitchTracker.EntryPath(entered, 150, 300, 600));
    }

    [Fact]
    public void EntryPathNeverTouchesTheTopOrBottomEdgeAndLimitsTheShift()
    {
        var path = EdgeSwitchTracker.EntryPath(InputEdge.Left, 540, 60, 600);

        Assert.All(path, step => Assert.InRange(Math.Abs(step.Y), 0, 300));
        Assert.Equal((0, 300), path[1]);
    }

    [Fact]
    public void EntryPathAssumesTheMiddleWhenTheReceiverHeightIsUnknownAndSkipsANoOpShift()
    {
        Assert.Single(EdgeSwitchTracker.EntryPath(InputEdge.Right, 300, null, 600));
        Assert.Equal((0, 60), EdgeSwitchTracker.EntryPath(InputEdge.Right, 360, null, 600)[1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => EdgeSwitchTracker.EntryPath(InputEdge.Left, -1, null, 600));
    }

    [Fact]
    public void LastRemoteVerticalFractionFollowsTheCursorUntilTheRemoteSessionEnds()
    {
        var tracker = new EdgeSwitchTracker();
        Assert.Null(tracker.LastRemoteVerticalFraction);

        tracker.EnterRemote(InputEdge.Left, 101, 101, 50, 20);
        tracker.ObserveRemote(0, 30);
        tracker.Reset();

        Assert.Equal(0.5, tracker.LastRemoteVerticalFraction);
    }

    [Theory]
    [InlineData(0, 0, 1000, 600, 60)]
    [InlineData(999, 0, 1000, 600, 540)]
    [InlineData(500, 0, 1001, 600, 300)]
    [InlineData(-300, -300, 1000, 600, 60)]
    [InlineData(2000, 0, 1000, 600, 540)]
    [InlineData(-50, 0, 1000, 600, 60)]
    public void EntryVerticalOffsetKeepsTheRelativeHeightWithinTheCornerMargins(
        int cursorY, int top, int height, int receiverHeight, int expected)
    {
        Assert.Equal(expected, EdgeSwitchTracker.EntryVerticalOffset(cursorY, top, height, receiverHeight));
    }

    [Fact]
    public void EntryVerticalOffsetRejectsUnusableReceiverHeights()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            EdgeSwitchTracker.EntryVerticalOffset(0, 0, 1000, EdgeSwitchTracker.MinimumReceiverHeight - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            EdgeSwitchTracker.EntryVerticalOffset(0, 0, 1000, EdgeSwitchTracker.MaximumReceiverHeight + 1));
    }

    [Fact]
    public void RemoteReturnToleratesSidewaysJitterButNotInwardMovement()
    {
        var tracker = new EdgeSwitchTracker();
        tracker.EnterRemote(InputEdge.Right, 100, 100, 50, 50);

        for (int i = 0; i < 4; i++)
        {
            Assert.False(tracker.ObserveRemote(0, 1));
            Assert.False(tracker.ObserveRemote(-10, 0));
        }

        Assert.False(tracker.ObserveRemote(5, 0));
        Assert.False(tracker.ObserveRemote(-5, 0));
        Assert.False(tracker.ObserveRemote(-40, 0));
        Assert.False(tracker.ObserveRemote(0, -1));
        Assert.True(tracker.ObserveRemote(-8, 0));
    }

    [Fact]
    public void ResetDiscardsRemoteEstimateAndPendingPush()
    {
        var tracker = new EdgeSwitchTracker();
        tracker.EnterRemote(InputEdge.Left, 100, 100, 50, 50);
        Assert.False(tracker.ObserveRemote(-100, 0));
        Assert.False(tracker.ObserveRemote(47, 0));

        tracker.Reset();

        Assert.False(tracker.ObserveRemote(1, 0));
    }
}
