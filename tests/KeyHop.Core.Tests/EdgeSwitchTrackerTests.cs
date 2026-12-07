using KeyHop.Core;
using Xunit;

namespace KeyHop.Core.Tests;

public sealed class EdgeSwitchTrackerTests
{
    [Theory]
    [InlineData(InputEdge.Left, 0, 50, -47, 0, -1, 0)]
    [InlineData(InputEdge.Top, 50, 0, 0, -47, 0, -1)]
    [InlineData(InputEdge.Right, 99, 50, 47, 0, 1, 0)]
    [InlineData(InputEdge.Bottom, 50, 99, 0, 47, 0, 1)]
    public void LocalEntryRequiresSustainedMovementIntoSelectedEdge(
        InputEdge edge, int cursorX, int cursorY, int firstX, int firstY, int secondX, int secondY)
    {
        var tracker = new EdgeSwitchTracker();

        Assert.False(tracker.ObserveLocal(firstX, firstY, cursorX, cursorY, 100, 100, edge));
        Assert.True(tracker.ObserveLocal(secondX, secondY, cursorX, cursorY, 100, 100, edge));
    }

    [Fact]
    public void TouchingEdgeOrMovingAlongItDoesNotEnter()
    {
        var tracker = new EdgeSwitchTracker();

        Assert.False(tracker.ObserveLocal(0, 0, 0, 50, 100, 100, InputEdge.Left));
        Assert.False(tracker.ObserveLocal(-20, 0, 1, 50, 100, 100, InputEdge.Left));
        Assert.False(tracker.ObserveLocal(-47, 0, 0, 50, 100, 100, InputEdge.Left));
        Assert.False(tracker.ObserveLocal(1, 0, 0, 50, 100, 100, InputEdge.Left));
        Assert.False(tracker.ObserveLocal(-47, 0, 0, 50, 100, 100, InputEdge.Left));
        Assert.True(tracker.ObserveLocal(-1, 0, 0, 50, 100, 100, InputEdge.Left));
    }

    [Theory]
    [InlineData(InputEdge.Left, 0, 50, -10, 0, 0, 1)]
    [InlineData(InputEdge.Top, 50, 0, 0, -10, 1, 0)]
    [InlineData(InputEdge.Right, 99, 50, 10, 0, 0, -1)]
    [InlineData(InputEdge.Bottom, 50, 99, 0, 10, -1, 0)]
    public void PerpendicularJitterDoesNotDiscardOutwardPush(
        InputEdge edge, int cursorX, int cursorY, int outX, int outY, int jitterX, int jitterY)
    {
        var tracker = new EdgeSwitchTracker();
        bool entered = false;

        for (int i = 0; i < 10 && !entered; i++)
        {
            Assert.False(tracker.ObserveLocal(jitterX, jitterY, cursorX, cursorY, 100, 100, edge));
            entered = tracker.ObserveLocal(outX, outY, cursorX, cursorY, 100, 100, edge);
        }

        Assert.True(entered);
    }

    [Fact]
    public void SlidingAlongEdgeWithSmallOutwardDriftDoesNotEnter()
    {
        var tracker = new EdgeSwitchTracker();

        for (int i = 0; i < 200; i++)
            Assert.False(tracker.ObserveLocal(-1, 5, 0, 50, 100, 100, InputEdge.Left));
    }

    [Fact]
    public void PushDiagonallyIntoEdgeEnters()
    {
        var tracker = new EdgeSwitchTracker();

        Assert.False(tracker.ObserveLocal(10, 10, 99, 50, 100, 100, InputEdge.Right));
        Assert.False(tracker.ObserveLocal(10, -10, 99, 50, 100, 100, InputEdge.Right));
        Assert.False(tracker.ObserveLocal(10, 10, 99, 50, 100, 100, InputEdge.Right));
        Assert.False(tracker.ObserveLocal(10, -10, 99, 50, 100, 100, InputEdge.Right));
        Assert.True(tracker.ObserveLocal(10, 10, 99, 50, 100, 100, InputEdge.Right));
    }

    [Theory]
    [InlineData(InputEdge.Left, 1, 0)]
    [InlineData(InputEdge.Top, 0, 1)]
    [InlineData(InputEdge.Right, -1, 0)]
    [InlineData(InputEdge.Bottom, 0, -1)]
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
    [InlineData(InputEdge.Left, 1, 0)]
    [InlineData(InputEdge.Right, -1, 0)]
    [InlineData(InputEdge.Top, 0, 1)]
    [InlineData(InputEdge.Bottom, 0, -1)]
    public void EntryPositioningMovesReceiverCursorToTheOppositeEdge(InputEdge entered, int signX, int signY)
    {
        var (x, y) = EdgeSwitchTracker.EntryPositioning(entered);

        Assert.Equal(signX * EdgeSwitchTracker.EntryPositioningDistance, x);
        Assert.Equal(signY * EdgeSwitchTracker.EntryPositioningDistance, y);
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
