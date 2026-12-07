namespace KeyHop.Core;

public enum InputEdge
{
    Left,
    Top,
    Right,
    Bottom
}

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

    public const int EntryPositioningDistance = 127 * 12;

    // The receiver cursor is placed on the edge opposite the one used to leave Windows.
    public static (int X, int Y) EntryPositioning(InputEdge enteredEdge) => enteredEdge switch
    {
        InputEdge.Left => (EntryPositioningDistance, 0),
        InputEdge.Right => (-EntryPositioningDistance, 0),
        InputEdge.Top => (0, EntryPositioningDistance),
        InputEdge.Bottom => (0, -EntryPositioningDistance),
        _ => throw new ArgumentOutOfRangeException(nameof(enteredEdge))
    };

    public bool ObserveLocal(int deltaX, int deltaY, int cursorX, int cursorY,
        int width, int height, InputEdge edge)
    {
        ValidateDimensions(width, height);
        bool atEdge = edge switch
        {
            InputEdge.Left => cursorX <= 0,
            InputEdge.Top => cursorY <= 0,
            InputEdge.Right => cursorX >= width - 1,
            InputEdge.Bottom => cursorY >= height - 1,
            _ => throw new ArgumentOutOfRangeException(nameof(edge))
        };
        if (!atEdge || MovesInward(deltaX, deltaY, edge))
        {
            ResetLocalPush();
            return false;
        }

        // Real devices interleave small sideways-only reports while pushing, so those must not discard the push.
        _localLateralDistance += LateralDistance(deltaX, deltaY, edge);
        if (_localLateralDistance > MaxLateralDrift)
        {
            ResetLocalPush();
            return false;
        }

        int outward = OutwardDistance(deltaX, deltaY, edge);
        if (outward == 0)
            return false;

        _localPushDistance = AddUpToThreshold(_localPushDistance, outward);
        if (_localPushDistance < RequiredPushDistance)
            return false;
        ResetLocalPush();
        return true;
    }

    public void EnterRemote(InputEdge enteredEdge, int width, int height, int cursorX, int cursorY)
    {
        ValidateDimensions(width, height);
        _remoteWidth = width;
        _remoteHeight = height;
        _remoteExitEdge = Opposite(enteredEdge);
        _remoteX = _remoteExitEdge switch
        {
            InputEdge.Left => 0,
            InputEdge.Right => width - 1,
            _ => Math.Clamp(cursorX, 0, width - 1)
        };
        _remoteY = _remoteExitEdge switch
        {
            InputEdge.Top => 0,
            InputEdge.Bottom => height - 1,
            _ => Math.Clamp(cursorY, 0, height - 1)
        };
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
            InputEdge.Top => _remoteY == 0,
            InputEdge.Right => _remoteX == _remoteWidth - 1,
            InputEdge.Bottom => _remoteY == _remoteHeight - 1,
            _ => false
        };
        if (!atExit || MovesInward(deltaX, deltaY, _remoteExitEdge))
        {
            ResetRemotePush();
        }
        else
        {
            _remoteLateralDistance += LateralDistance(deltaX, deltaY, _remoteExitEdge);
            if (_remoteLateralDistance > MaxLateralDrift)
            {
                ResetRemotePush();
            }
            else
            {
                int outward = OutwardDistance(deltaX, deltaY, _remoteExitEdge);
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

    private static bool MovesInward(int deltaX, int deltaY, InputEdge edge) => edge switch
    {
        InputEdge.Left => deltaX > 0,
        InputEdge.Top => deltaY > 0,
        InputEdge.Right => deltaX < 0,
        InputEdge.Bottom => deltaY < 0,
        _ => false
    };

    private static int LateralDistance(int deltaX, int deltaY, InputEdge edge)
    {
        long lateral = edge is InputEdge.Left or InputEdge.Right ? Math.Abs((long)deltaY) : Math.Abs((long)deltaX);
        return (int)Math.Min(lateral, MaxLateralDrift + 1L);
    }

    private static InputEdge Opposite(InputEdge edge) => edge switch
    {
        InputEdge.Left => InputEdge.Right,
        InputEdge.Top => InputEdge.Bottom,
        InputEdge.Right => InputEdge.Left,
        InputEdge.Bottom => InputEdge.Top,
        _ => throw new ArgumentOutOfRangeException(nameof(edge))
    };

    private static int OutwardDistance(int deltaX, int deltaY, InputEdge edge) => edge switch
    {
        InputEdge.Left when deltaX < 0 => (int)Math.Min(-(long)deltaX, RequiredPushDistance),
        InputEdge.Top when deltaY < 0 => (int)Math.Min(-(long)deltaY, RequiredPushDistance),
        InputEdge.Right when deltaX > 0 => Math.Min(deltaX, RequiredPushDistance),
        InputEdge.Bottom when deltaY > 0 => Math.Min(deltaY, RequiredPushDistance),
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
