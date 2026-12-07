namespace KeyHop.Core;

public enum InputEdge
{
    Left,
    Right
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
        _ => throw new ArgumentOutOfRangeException(nameof(enteredEdge))
    };

    public bool ObserveLocal(int deltaX, int deltaY, int cursorX, int cursorY,
        int width, int height, InputEdge edge)
    {
        ValidateDimensions(width, height);
        bool atEdge = edge switch
        {
            InputEdge.Left => cursorX <= 0,
            InputEdge.Right => cursorX >= width - 1,
            _ => throw new ArgumentOutOfRangeException(nameof(edge))
        };
        if (!atEdge || MovesInward(deltaX, edge))
        {
            ResetLocalPush();
            return false;
        }

        // Real devices interleave small sideways-only reports while pushing, so those must not discard the push.
        _localLateralDistance += LateralDistance(deltaY);
        if (_localLateralDistance > MaxLateralDrift)
        {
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
