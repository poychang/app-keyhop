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
    double MaximumSendMilliseconds);

public sealed class InputRelay
{
    public static readonly TimeSpan MaximumQueueAge = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan SendTimeout = TimeSpan.FromMilliseconds(750);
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
    private readonly TaskCompletionSource<InputStopReason> _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _cancelling = Task.CompletedTask;
    private long _mouseEvents;
    private long _coalescedMouseEvents;
    private long _reportsSent;
    private long _queueTicks;
    private long _sendTicks;
    private long _maximumQueueTicks;
    private long _maximumSendTicks;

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
            return new(
                Interlocked.Read(ref _mouseEvents),
                Interlocked.Read(ref _coalescedMouseEvents),
                Interlocked.Read(ref _reportsSent),
                AverageMilliseconds(Interlocked.Read(ref _queueTicks), queueCount),
                PercentileMilliseconds(_queueHistogram, queueCount, Interlocked.Read(ref _maximumQueueTicks)),
                ToMilliseconds(Interlocked.Read(ref _maximumQueueTicks)),
                AverageMilliseconds(Interlocked.Read(ref _sendTicks), sendCount),
                PercentileMilliseconds(_sendHistogram, sendCount, Interlocked.Read(ref _maximumSendTicks)),
                ToMilliseconds(Interlocked.Read(ref _maximumSendTicks)));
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
            added = _buffer.TryAddMouse(x, y, wheel, buttons, _clock.GetTimestamp(), out coalesced);
            if (added)
            {
                Interlocked.Increment(ref _mouseEvents);
                if (coalesced)
                    Interlocked.Increment(ref _coalescedMouseEvents);
                SignalSender();
            }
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
                TimeSpan queueDuration = _clock.GetElapsedTime(timestamp);
                RecordDuration(_queueHistogram, ref _queueTicks, ref _maximumQueueTicks, queueDuration);
                if (queueDuration > MaximumQueueAge)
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
                    }
                    finally
                    {
                        RecordDuration(_sendHistogram, ref _sendTicks, ref _maximumSendTicks,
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

    private void RecordDuration(long[] histogram, ref long total, ref long maximum, TimeSpan duration)
    {
        long ticks = Math.Max(0, duration.Ticks);
        Interlocked.Add(ref total, ticks);
        UpdateMaximum(ref maximum, ticks);
        int bucket = 0;
        while (bucket < DurationBucketLimits.Length && ticks > DurationBucketLimits[bucket])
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

    private static double PercentileMilliseconds(long[] histogram, long count, long maximumTicks)
    {
        if (count == 0)
            return 0;
        long target = (long)Math.Ceiling(count * 0.95);
        long seen = 0;
        for (int bucket = 0; bucket < histogram.Length; bucket++)
        {
            seen += Interlocked.Read(ref histogram[bucket]);
            if (seen >= target)
                return bucket == DurationBucketLimits.Length
                    ? ToMilliseconds(maximumTicks)
                    : ToMilliseconds(DurationBucketLimits[bucket]);
        }
        return 0;
    }

    private static double ToMilliseconds(long ticks) =>
        (double)ticks / TimeSpan.TicksPerMillisecond;
}
