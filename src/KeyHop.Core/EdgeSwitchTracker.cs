namespace KeyHop.Core;

public enum InputEdge
{
    Left,
    Right
}

public enum EntryPlacement
{
    // Always start at the top corner of the entry side.
    Corner,
    // Map the Windows cursor's vertical position onto the receiver.
    Relative
}

// Aggregates only: counts, the desktop bounds, and the smallest cursor distance to the selected edge.
public readonly record struct EdgeDiagnostics(
    long RawEvents, long OutwardEvents, long OutwardEdgeEvents, long CursorJumps, long Entries,
    long InwardResets = 0, long LateralResets = 0, int? ClosestEdgeDistance = null,
    int VirtualLeft = 0, int VirtualRight = 0);

public sealed class EdgeSwitchTracker
{
    public const int RequiredPushDistance = 48;
    public const int MaxLateralDrift = 128;

    private int _localPushDistance;
    private int _localLateralDistance;
    private int _remotePushDistance;
    private int _remoteLateralDistance;
    private int _remoteX;
    private int _remoteY;
    private int _remoteWidth;
    private int _remoteHeight;
    private InputEdge _remoteExitEdge;
    private bool _remote;

    // Large enough to cross the whole iPad screen from the opposite edge; the receiver clamps the excess at its screen edge.
    public const int EntryPositioningDistance = 127 * 40;

    // Counts to step away from the side edge before the cursor is sent to the top, so it never visits a
    // screen corner (iPadOS hot corners open Notification Center, Control Center and Quick Note).
    // The clearance is half the receiver height estimate, which lands mid-screen on 4:3 landscape and portrait
    // iPads alike; the real distance depends on iPadOS pointer acceleration and is an estimate.
    public const int MinimumCornerClearance = 160;

    public static int CornerClearance(int receiverHeight)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(receiverHeight, MinimumReceiverHeight);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(receiverHeight, MaximumReceiverHeight);
        return Math.Max(MinimumCornerClearance, receiverHeight / 2);
    }

    // Starts every entry at the top corner of the entry side, then nudges the cursor left, up, right and down by
    // one count each so it leaves the clamped corner state before the user's own relative movement begins.
    public static IReadOnlyList<(int X, int Y)> CornerEntryPath(InputEdge enteredEdge)
    {
        int side = enteredEdge switch
        {
            InputEdge.Left => EntryPositioningDistance,
            InputEdge.Right => -EntryPositioningDistance,
            _ => throw new ArgumentOutOfRangeException(nameof(enteredEdge))
        };
        return [(side, -EntryPositioningDistance), (-1, 0), (0, -1), (1, 0), (0, 1)];
    }

    // Ordered, unmerged receiver cursor jumps. The cursor is clamped to the entry side, moved toward the
    // middle of the screen, sent to the top there and moved down to the requested offset, and only then
    // returned to the entry side, so neither clamp happens at a corner.
    public static IReadOnlyList<(int X, int Y)> EntryPath(InputEdge enteredEdge, int verticalOffset, int receiverHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(verticalOffset);
        int side = enteredEdge switch
        {
            InputEdge.Left => EntryPositioningDistance,
            InputEdge.Right => -EntryPositioningDistance,
            _ => throw new ArgumentOutOfRangeException(nameof(enteredEdge))
        };
        int clearance = CornerClearance(receiverHeight);
        int inward = side > 0 ? -clearance : clearance;
        List<(int X, int Y)> path = [(side, 0), (inward, 0), (0, -EntryPositioningDistance)];
        if (verticalOffset > 0)
            path.Add((0, verticalOffset));
        path.Add((side, 0));
        return path;
    }

    // The receiver screen size cannot be queried, so this is the HID count span that approximates its height.
    public const int DefaultReceiverHeight = 600;
    public const int MinimumReceiverHeight = 100;
    public const int MaximumReceiverHeight = 5000;

    // The mapped position keeps this fraction of the receiver height clear of the top and bottom edges so the
    // cursor does not land in a corner.
    public const double VerticalMargin = 0.1;

    // Maps where the cursor was on the Windows desktop (top..top+height) to a downward offset from the receiver's top.
    public static int EntryVerticalOffset(int cursorY, int top, int height, int receiverHeight)
    {
        ValidateDimensions(1, height);
        ArgumentOutOfRangeException.ThrowIfLessThan(receiverHeight, MinimumReceiverHeight);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(receiverHeight, MaximumReceiverHeight);
        if (height == 1)
            return receiverHeight / 2;
        double fraction = Math.Clamp((cursorY - (double)top) / (height - 1), VerticalMargin, 1.0 - VerticalMargin);
        return (int)Math.Round(fraction * receiverHeight);
    }

    // Another tool may park the cursor a pixel or two short of the physical edge.
    public const int EdgeTolerance = 2;
    private const int JumpThreshold = 400;

    private long _rawEvents;
    private long _outwardEvents;
    private long _edgeEvents;
    private long _jumpEvents;
    private long _entries;
    private long _inwardResets;
    private long _lateralResets;
    private int _closestDistance = int.MaxValue;
    private int _virtualLeft;
    private int _virtualRight;
    private int _lastCursorX = int.MinValue;
    private InputEdge? _autoEdge;

    public EdgeDiagnostics Diagnostics => new(
        Interlocked.Read(ref _rawEvents), Interlocked.Read(ref _outwardEvents),
        Interlocked.Read(ref _edgeEvents), Interlocked.Read(ref _jumpEvents),
        Interlocked.Read(ref _entries), Interlocked.Read(ref _inwardResets),
        Interlocked.Read(ref _lateralResets),
        Volatile.Read(ref _closestDistance) is var closest && closest != int.MaxValue ? closest : null,
        Volatile.Read(ref _virtualLeft), Volatile.Read(ref _virtualRight));

    // Watches both outermost edges and reports which one the user pushed through.
    public InputEdge? ObserveLocalAuto(int deltaX, int deltaY, int cursorX, int cursorY, int left, int right)
    {
        if (right <= left)
            throw new ArgumentOutOfRangeException(nameof(right));
        // The cursor position decides the edge so inward moves at an edge still reset that edge's push.
        InputEdge edge = cursorX <= left + EdgeTolerance ? InputEdge.Left
            : cursorX >= right - 1 - EdgeTolerance ? InputEdge.Right
            : deltaX < 0 ? InputEdge.Left : InputEdge.Right;
        if (_autoEdge != edge)
        {
            ResetLocalPush();
            _autoEdge = edge;
        }
        return ObserveLocal(deltaX, deltaY, cursorX, cursorY, left, right, edge) ? edge : null;
    }

    // left/right bound the whole virtual desktop, so on several monitors they are the outermost edges.
    public bool ObserveLocal(int deltaX, int deltaY, int cursorX, int cursorY,
        int left, int right, InputEdge edge)
    {
        if (right <= left)
            throw new ArgumentOutOfRangeException(nameof(right));
        Interlocked.Increment(ref _rawEvents);
        if (_lastCursorX != int.MinValue && Math.Abs((long)cursorX - _lastCursorX) > JumpThreshold)
            Interlocked.Increment(ref _jumpEvents);
        _lastCursorX = cursorX;

        bool atEdge = edge switch
        {
            InputEdge.Left => cursorX <= left + EdgeTolerance,
            InputEdge.Right => cursorX >= right - 1 - EdgeTolerance,
            _ => throw new ArgumentOutOfRangeException(nameof(edge))
        };
        Volatile.Write(ref _virtualLeft, left);
        Volatile.Write(ref _virtualRight, right);
        if (OutwardDistance(deltaX, edge) > 0)
        {
            Interlocked.Increment(ref _outwardEvents);
            if (atEdge)
                Interlocked.Increment(ref _edgeEvents);
            int distance = edge == InputEdge.Left ? cursorX - left : right - 1 - cursorX;
            if (distance < Volatile.Read(ref _closestDistance))
                Volatile.Write(ref _closestDistance, distance);
        }
        if (!atEdge || MovesInward(deltaX, edge))
        {
            if (atEdge)
                Interlocked.Increment(ref _inwardResets);
            ResetLocalPush();
            return false;
        }

        // Real devices interleave small sideways-only reports while pushing, so those must not discard the push.
        _localLateralDistance += LateralDistance(deltaY);
        if (_localLateralDistance > MaxLateralDrift)
        {
            Interlocked.Increment(ref _lateralResets);
            ResetLocalPush();
            return false;
        }

        int outward = OutwardDistance(deltaX, edge);
        if (outward == 0)
            return false;

        _localPushDistance = AddUpToThreshold(_localPushDistance, outward);
        if (_localPushDistance < RequiredPushDistance)
            return false;
        ResetLocalPush();
        Interlocked.Increment(ref _entries);
        return true;
    }

    public void EnterRemote(InputEdge enteredEdge, int width, int height, int cursorX, int cursorY)
    {
        ValidateDimensions(width, height);
        _remoteWidth = width;
        _remoteHeight = height;
        _remoteExitEdge = Opposite(enteredEdge);
        _remoteX = _remoteExitEdge == InputEdge.Left ? 0 : width - 1;
        _remoteY = Math.Clamp(cursorY, 0, height - 1);
        ResetRemotePush();
        ResetLocalPush();
        _remote = true;
    }

    public bool ObserveRemote(int deltaX, int deltaY)
    {
        if (!_remote)
            return false;

        bool atExit = _remoteExitEdge switch
        {
            InputEdge.Left => _remoteX == 0,
            InputEdge.Right => _remoteX == _remoteWidth - 1,
            _ => false
        };
        if (!atExit || MovesInward(deltaX, _remoteExitEdge))
        {
            ResetRemotePush();
        }
        else
        {
            _remoteLateralDistance += LateralDistance(deltaY);
            if (_remoteLateralDistance > MaxLateralDrift)
            {
                ResetRemotePush();
            }
            else
            {
                int outward = OutwardDistance(deltaX, _remoteExitEdge);
                if (outward > 0)
                {
                    _remotePushDistance = AddUpToThreshold(_remotePushDistance, outward);
                    if (_remotePushDistance >= RequiredPushDistance)
                    {
                        Reset();
                        return true;
                    }
                }
            }
        }

        _remoteX = ClampCoordinate((long)_remoteX + deltaX, _remoteWidth);
        _remoteY = ClampCoordinate((long)_remoteY + deltaY, _remoteHeight);
        return false;
    }

    public void ResetDiagnostics()
    {
        Interlocked.Exchange(ref _rawEvents, 0);
        Interlocked.Exchange(ref _outwardEvents, 0);
        Interlocked.Exchange(ref _edgeEvents, 0);
        Interlocked.Exchange(ref _jumpEvents, 0);
        Interlocked.Exchange(ref _entries, 0);
        Interlocked.Exchange(ref _inwardResets, 0);
        Interlocked.Exchange(ref _lateralResets, 0);
        Volatile.Write(ref _closestDistance, int.MaxValue);
    }

    public void Reset()
    {
        ResetLocalPush();
        ResetRemotePush();
        _remoteWidth = 0;
        _remoteHeight = 0;
        _remote = false;
    }

    private void ResetRemotePush()
    {
        _remotePushDistance = 0;
        _remoteLateralDistance = 0;
    }

    public void ResetLocalPush()
    {
        _localPushDistance = 0;
        _localLateralDistance = 0;
    }

    private static bool MovesInward(int deltaX, InputEdge edge) => edge switch
    {
        InputEdge.Left => deltaX > 0,
        InputEdge.Right => deltaX < 0,
        _ => false
    };

    private static int LateralDistance(int deltaY) =>
        (int)Math.Min(Math.Abs((long)deltaY), MaxLateralDrift + 1L);

    private static InputEdge Opposite(InputEdge edge) => edge switch
    {
        InputEdge.Left => InputEdge.Right,
        InputEdge.Right => InputEdge.Left,
        _ => throw new ArgumentOutOfRangeException(nameof(edge))
    };

    private static int OutwardDistance(int deltaX, InputEdge edge) => edge switch
    {
        InputEdge.Left when deltaX < 0 => (int)Math.Min(-(long)deltaX, RequiredPushDistance),
        InputEdge.Right when deltaX > 0 => Math.Min(deltaX, RequiredPushDistance),
        _ => 0
    };

    private static int AddUpToThreshold(int current, int amount) =>
        (int)Math.Min(RequiredPushDistance, (long)current + amount);

    private static int ClampCoordinate(long value, int size) =>
        (int)Math.Clamp(value, 0, size - 1L);

    private static void ValidateDimensions(int width, int height)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height));
    }
}
