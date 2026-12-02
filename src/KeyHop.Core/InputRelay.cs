namespace KeyHop.Core;

public enum InputStopReason
{
    Returned,
    ForceReturn,
    ReceiverUnavailable,
    TransportFailure,
    TransportTimeout,
    Backpressure,
    UnsupportedInput,
    DesktopChanged,
    HookFailure,
    Stopped
}

public interface IInputTransport
{
    Task SendAsync(InputReport report, CancellationToken cancellationToken);
    Task<bool> ReleaseAsync(CancellationToken cancellationToken);
}

public sealed class InputRelay
{
    public static readonly TimeSpan MaximumQueueAge = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan SendTimeout = TimeSpan.FromMilliseconds(750);
    private readonly object _gate = new();
    private readonly InputHandoff _handoff = new();
    private readonly InputReportBuffer _buffer = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly IInputTransport _transport;
    private readonly Action<InputStopReason> _onStopped;
    private readonly TimeProvider _clock;
    private readonly TaskCompletionSource<InputStopReason> _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _cancelling = Task.CompletedTask;

    public InputRelay(IInputTransport transport, ReceiverState state, Action<InputStopReason> onStopped,
        TimeProvider? clock = null)
    {
        if (!_handoff.TryEnterRemote(state))
            throw new InvalidOperationException("Input capture requires a ready receiver.");
        _transport = transport;
        _onStopped = onStopped;
        _clock = clock ?? TimeProvider.System;
        Completion = Task.Run(RunAsync);
    }

    public bool IsActive
    {
        get { lock (_gate) return _handoff.Destination == InputDestination.Receiver; }
    }

    public Task Completion { get; }
    public Task<InputStopReason> Stopped => _stopped.Task;
    public InputStopReason StopReason { get; private set; }
    public Exception? Failure { get; private set; }
    public bool Released { get; private set; }

    public bool TryKeyboard(byte[] report) =>
        Enqueue(() => _buffer.TryAddKeyboard(report, _clock.GetTimestamp()));

    public bool TryMouse(int x, int y, int wheel, byte buttons) =>
        Enqueue(() => _buffer.TryAddMouse(x, y, wheel, buttons, _clock.GetTimestamp()));

    private bool Enqueue(Func<bool> add)
    {
        lock (_gate)
        {
            if (_handoff.Destination != InputDestination.Receiver)
                return false;
            if (add())
            {
                if (_signal.CurrentCount == 0)
                    _signal.Release();
                return true;
            }
        }
        Stop(InputStopReason.Backpressure);
        return false;
    }

    public void Stop(InputStopReason reason)
    {
        lock (_gate)
        {
            if (!_handoff.ReturnToWindows())
                return;
            StopReason = reason;
            _buffer.Clear();
            // Cancellation can call into WinRT; never execute those callbacks on a hook thread.
            _cancelling = Task.Run(_stop.Cancel);
        }
        _stopped.TrySetResult(reason);
        _onStopped(reason);
    }

    private async Task RunAsync()
    {
        try
        {
            while (IsActive)
            {
                InputReport report;
                long timestamp;
                bool available;
                lock (_gate)
                    available = _buffer.TryRead(out report, out timestamp);
                if (!available)
                {
                    await _signal.WaitAsync(_stop.Token);
                    continue;
                }
                if (_clock.GetElapsedTime(timestamp) > MaximumQueueAge)
                {
                    Stop(InputStopReason.Backpressure);
                    break;
                }
                using var timeout = new CancellationTokenSource(SendTimeout);
                using var registration = timeout.Token.Register(() => Stop(InputStopReason.TransportTimeout));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, timeout.Token);
                if (IsActive)
                    await _transport.SendAsync(report, linked.Token);
            }
        }
        catch (OperationCanceledException) when (!IsActive) { }
        catch (Exception exception)
        {
            Failure = exception;
            Stop(InputStopReason.TransportFailure);
        }
        finally
        {
            Stop(InputStopReason.Stopped);
            try
            {
                await _cancelling;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                Released = await _transport.ReleaseAsync(timeout.Token).WaitAsync(timeout.Token);
            }
            catch (Exception exception)
            {
                Failure ??= exception;
            }
            _signal.Dispose();
            _stop.Dispose();
        }
    }
}
