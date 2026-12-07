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

public readonly record struct InputRelayMetrics(
    long MouseEvents,
    long CoalescedMouseEvents,
    long ReportsSent,
    double AverageQueueMilliseconds,
    double P95QueueMilliseconds,
    double MaximumQueueMilliseconds,
    double AverageSendMilliseconds,
    double P95SendMilliseconds,
    double MaximumSendMilliseconds,
    long WheelEvents,
    long MovementIntervals,
    long BurstMovementIntervals,
    double P50MovementIntervalMilliseconds,
    double P95MovementIntervalMilliseconds,
    double MaximumMovementIntervalMilliseconds);

public sealed class InputRelay
{
    public static readonly TimeSpan MaximumQueueAge = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan SendTimeout = TimeSpan.FromMilliseconds(750);
    public static readonly TimeSpan MaximumMovementInterval = TimeSpan.FromMilliseconds(100);
    private static readonly long[] DurationBucketLimits =
    [
        TimeSpan.TicksPerMillisecond,
        2 * TimeSpan.TicksPerMillisecond,
        5 * TimeSpan.TicksPerMillisecond,
        10 * TimeSpan.TicksPerMillisecond,
        20 * TimeSpan.TicksPerMillisecond,
        50 * TimeSpan.TicksPerMillisecond,
        100 * TimeSpan.TicksPerMillisecond,
        250 * TimeSpan.TicksPerMillisecond,
        500 * TimeSpan.TicksPerMillisecond
    ];
    // Finer buckets separate a device's steady report cadence from events delivered in bursts.
    private static readonly long[] IntervalBucketLimits =
    [
        TimeSpan.TicksPerMillisecond,
        2 * TimeSpan.TicksPerMillisecond,
        4 * TimeSpan.TicksPerMillisecond,
        6 * TimeSpan.TicksPerMillisecond,
        8 * TimeSpan.TicksPerMillisecond,
        10 * TimeSpan.TicksPerMillisecond,
        12 * TimeSpan.TicksPerMillisecond,
        16 * TimeSpan.TicksPerMillisecond,
        20 * TimeSpan.TicksPerMillisecond,
        30 * TimeSpan.TicksPerMillisecond,
        50 * TimeSpan.TicksPerMillisecond
    ];
    private readonly object _gate = new();
    private readonly InputHandoff _handoff = new();
    private readonly InputReportBuffer _buffer = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly IInputTransport _transport;
    private readonly Action<InputStopReason> _onStopped;
    private readonly TimeProvider _clock;
    private readonly long[] _queueHistogram = new long[DurationBucketLimits.Length + 1];
    private readonly long[] _sendHistogram = new long[DurationBucketLimits.Length + 1];
    private readonly long[] _intervalHistogram = new long[IntervalBucketLimits.Length + 1];
    private readonly TaskCompletionSource<InputStopReason> _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _cancelling = Task.CompletedTask;
    private long _mouseEvents;
    private long _coalescedMouseEvents;
    private long _wheelEvents;
    private long _reportsSent;
    private long _positioningSentAt;
    private long _queueTicks;
    private long _sendTicks;
    private long _intervalTicks;
    private long _maximumQueueTicks;
    private long _maximumSendTicks;
    private long _maximumIntervalTicks;
    private long _lastMovement;
    private bool _hasMovement;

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

    public InputRelayMetrics Metrics
    {
        get
        {
            long queueCount = HistogramCount(_queueHistogram);
            long sendCount = HistogramCount(_sendHistogram);
            long intervalCount = HistogramCount(_intervalHistogram);
            long maximumInterval = Interlocked.Read(ref _maximumIntervalTicks);
            return new(
                Interlocked.Read(ref _mouseEvents),
                Interlocked.Read(ref _coalescedMouseEvents),
                Interlocked.Read(ref _reportsSent),
                AverageMilliseconds(Interlocked.Read(ref _queueTicks), queueCount),
                PercentileMilliseconds(_queueHistogram, DurationBucketLimits, queueCount, Interlocked.Read(ref _maximumQueueTicks), 0.95),
                ToMilliseconds(Interlocked.Read(ref _maximumQueueTicks)),
                AverageMilliseconds(Interlocked.Read(ref _sendTicks), sendCount),
                PercentileMilliseconds(_sendHistogram, DurationBucketLimits, sendCount, Interlocked.Read(ref _maximumSendTicks), 0.95),
                ToMilliseconds(Interlocked.Read(ref _maximumSendTicks)),
                Interlocked.Read(ref _wheelEvents),
                intervalCount,
                Interlocked.Read(ref _intervalHistogram[0]),
                PercentileMilliseconds(_intervalHistogram, IntervalBucketLimits, intervalCount, maximumInterval, 0.50),
                PercentileMilliseconds(_intervalHistogram, IntervalBucketLimits, intervalCount, maximumInterval, 0.95),
                ToMilliseconds(maximumInterval));
        }
    }

    public bool TryKeyboard(byte[] report)
    {
        bool added;
        lock (_gate)
        {
            if (_handoff.Destination != InputDestination.Receiver)
                return false;
            added = _buffer.TryAddKeyboard(report, _clock.GetTimestamp());
            if (added)
                SignalSender();
        }
        if (!added)
            Stop(InputStopReason.Backpressure);
        return added;
    }

    public bool TryMouse(int x, int y, int wheel, byte buttons)
    {
        bool added;
        bool coalesced;
        lock (_gate)
        {
            if (_handoff.Destination != InputDestination.Receiver)
                return false;
            long timestamp = _clock.GetTimestamp();
            added = _buffer.TryAddMouse(x, y, wheel, buttons, timestamp, out coalesced);
            if (added)
            {
                Interlocked.Increment(ref _mouseEvents);
                if (coalesced)
                    Interlocked.Increment(ref _coalescedMouseEvents);
                if (wheel != 0)
                    Interlocked.Increment(ref _wheelEvents);
                else if (x != 0 || y != 0)
                    RecordMovement(timestamp);
                SignalSender();
            }
        }
        if (!added)
            Stop(InputStopReason.Backpressure);
        return added;
    }

    public bool TryPositionAtEdge(int x, int y)
    {
        bool added;
        lock (_gate)
        {
            if (_handoff.Destination != InputDestination.Receiver)
                return false;
            added = _buffer.TryAddJump(x, y, _clock.GetTimestamp());
            if (added)
                SignalSender();
        }
        if (!added)
            Stop(InputStopReason.Backpressure);
        return added;
    }

    private void SignalSender()
    {
        if (_signal.CurrentCount == 0)
            _signal.Release();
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
                TimeSpan queueDuration = _clock.GetElapsedTime(Math.Max(timestamp, Volatile.Read(ref _positioningSentAt)));
                if (!report.Positioning)
                    RecordDuration(_queueHistogram, DurationBucketLimits, ref _queueTicks, ref _maximumQueueTicks, queueDuration);
                // A positioning jump is deliberately many reports long, so it is paced by the transport instead,
                // and movement queued behind it is aged from the moment the jump finished.
                if (!report.Positioning && queueDuration > MaximumQueueAge)
                {
                    Stop(InputStopReason.Backpressure);
                    break;
                }
                using var timeout = new CancellationTokenSource(SendTimeout);
                using var registration = timeout.Token.Register(() => Stop(InputStopReason.TransportTimeout));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, timeout.Token);
                if (IsActive)
                {
                    long sendStarted = _clock.GetTimestamp();
                    try
                    {
                        await _transport.SendAsync(report, linked.Token);
                        Interlocked.Increment(ref _reportsSent);
                        if (report.Positioning)
                            Volatile.Write(ref _positioningSentAt, _clock.GetTimestamp());
                    }
                    finally
                    {
                        RecordDuration(_sendHistogram, DurationBucketLimits, ref _sendTicks, ref _maximumSendTicks,
                            _clock.GetElapsedTime(sendStarted));
                    }
                }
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

    private void RecordMovement(long timestamp)
    {
        if (_hasMovement)
        {
            TimeSpan interval = _clock.GetElapsedTime(_lastMovement, timestamp);
            // Longer gaps are pauses between gestures, not the device's delivery cadence.
            if (interval <= MaximumMovementInterval)
                RecordDuration(_intervalHistogram, IntervalBucketLimits, ref _intervalTicks, ref _maximumIntervalTicks, interval);
        }
        _lastMovement = timestamp;
        _hasMovement = true;
    }

    private static void RecordDuration(long[] histogram, long[] limits, ref long total, ref long maximum, TimeSpan duration)
    {
        long ticks = Math.Max(0, duration.Ticks);
        Interlocked.Add(ref total, ticks);
        UpdateMaximum(ref maximum, ticks);
        int bucket = 0;
        while (bucket < limits.Length && ticks > limits[bucket])
            bucket++;
        Interlocked.Increment(ref histogram[bucket]);
    }

    private static void UpdateMaximum(ref long maximum, long value)
    {
        long current;
        while (value > (current = Interlocked.Read(ref maximum)) &&
            Interlocked.CompareExchange(ref maximum, value, current) != current) { }
    }

    private static long HistogramCount(long[] histogram)
    {
        long count = 0;
        for (int index = 0; index < histogram.Length; index++)
            count += Interlocked.Read(ref histogram[index]);
        return count;
    }

    private static double AverageMilliseconds(long ticks, long count) =>
        count == 0 ? 0 : (double)ticks / count / TimeSpan.TicksPerMillisecond;

    private static double PercentileMilliseconds(long[] histogram, long[] limits, long count, long maximumTicks, double percentile)
    {
        if (count == 0)
            return 0;
        long target = (long)Math.Ceiling(count * percentile);
        long seen = 0;
        for (int bucket = 0; bucket < histogram.Length; bucket++)
        {
            seen += Interlocked.Read(ref histogram[bucket]);
            if (seen >= target)
                return bucket == limits.Length
                    ? ToMilliseconds(maximumTicks)
                    : ToMilliseconds(limits[bucket]);
        }
        return 0;
    }

    private static double ToMilliseconds(long ticks) =>
        (double)ticks / TimeSpan.TicksPerMillisecond;
}
