using Xunit;

namespace KeyHop.Core.Tests;

public sealed class InputRelayTests
{
    [Fact]
    public void MotionCoalescingPreservesClickAndKeyboardOrderAndSplitsLargeDeltas()
    {
        var buffer = new InputReportBuffer();
        Assert.True(buffer.TryAddMouse(0, 0, 0, 1, 10));
        Assert.True(buffer.TryAddMouse(100, -100, 0, 1, 20));
        Assert.True(buffer.TryAddMouse(200, -200, 0, 1, 30));
        Assert.True(buffer.TryAddKeyboard(HidReports.Keyboard(0, 4), 40));
        Assert.True(buffer.TryAddMouse(0, 0, 0, 0, 50));
        List<InputReport> reports = [];
        List<long> timestamps = [];
        while (buffer.TryRead(out var report, out long timestamp))
        {
            reports.Add(report);
            timestamps.Add(timestamp);
        }

        Assert.Equal(6, reports.Count);
        Assert.Equal(HidReports.Mouse(buttons: 1), reports[0].Data);
        Assert.Equal(HidReports.Mouse(127, -127, buttons: 1), reports[1].Data);
        Assert.Equal(HidReports.Mouse(127, -127, buttons: 1), reports[2].Data);
        Assert.Equal(HidReports.Mouse(46, -46, buttons: 1), reports[3].Data);
        Assert.Equal(InputReportKind.Keyboard, reports[4].Kind);
        Assert.Equal(HidReports.Keyboard(0, 4), reports[4].Data);
        Assert.Equal(HidReports.Mouse(), reports[5].Data);
        Assert.Equal(new long[] { 10, 20, 20, 20, 40, 50 }, timestamps);
    }

    [Fact]
    public void QueueRejectsOverflowWithoutLosingAnAcceptedKeyRelease()
    {
        var buffer = new InputReportBuffer();
        for (int i = 0; i < InputReportBuffer.Capacity; i++)
            Assert.True(buffer.TryAddKeyboard(i % 2 == 0 ? HidReports.Keyboard(0, 4) : HidReports.Keyboard(), i));
        Assert.False(buffer.TryAddKeyboard(HidReports.Keyboard(0, 5), 200));
        int count = 0;
        InputReport last = default;
        while (buffer.TryRead(out last, out _))
        {
            count++;
            if (count == InputReportBuffer.Capacity)
                Assert.Equal(new byte[8], last.Data);
        }
        Assert.Equal(InputReportBuffer.Capacity, count);
        Assert.False(buffer.TryAddMouse(int.MaxValue, 0, 0, 0, 0));
        Assert.False(buffer.TryRead(out _, out _));
    }

    [Theory]
    [InlineData(ReceiverState.AwaitingAuthorization)]
    [InlineData(ReceiverState.AwaitingChannels)]
    [InlineData(ReceiverState.Suspended)]
    public void RelayCannotStartForAnUnreadyReceiver(ReceiverState state)
    {
        Assert.Throws<InvalidOperationException>(() => new InputRelay(new Transport(), state, _ => { }));
    }

    [Fact]
    public async Task ForceReturnRestoresLocalBeforeBlockedSendAndReleaseFinish()
    {
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport
        {
            Send = token => Task.Delay(Timeout.Infinite, token),
            Release = token => releaseGate.Task.WaitAsync(token)
        };
        bool local = false;
        var relay = new InputRelay(transport, ReceiverState.Ready, _ => local = true);
        Assert.True(relay.TryKeyboard(HidReports.Keyboard(0, 4)));
        await transport.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        relay.Stop(InputStopReason.ForceReturn);
        Assert.True(local);
        Assert.False(relay.IsActive);
        Assert.False(relay.TryKeyboard(HidReports.Keyboard(0, 5)));
        await transport.ReleaseEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(relay.Completion.IsCompleted);
        releaseGate.SetResult();
        await relay.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(relay.Released);
        Assert.Equal(InputStopReason.ForceReturn, relay.StopReason);
        Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task FailedSendReturnsLocalAndDiscardsPendingReports()
    {
        var fail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport { Send = _ => fail.Task };
        bool local = false;
        var relay = new InputRelay(transport, ReceiverState.Ready, _ => local = true);
        relay.TryKeyboard(HidReports.Keyboard(0, 4));
        await transport.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        relay.TryKeyboard(HidReports.Keyboard());
        fail.SetException(new IOException("Simulated transport failure."));
        await relay.Completion.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.True(local);
        Assert.Equal(InputStopReason.TransportFailure, relay.StopReason);
        Assert.IsType<IOException>(relay.Failure);
        Assert.True(relay.Released);
        Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task BackpressureReturnsLocalInsteadOfDroppingKeyTransitions()
    {
        var transport = new Transport { Send = token => Task.Delay(Timeout.Infinite, token) };
        bool local = false;
        var relay = new InputRelay(transport, ReceiverState.Ready, _ => local = true);
        relay.TryKeyboard(HidReports.Keyboard(0, 4));
        await transport.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        for (int i = 0; i < InputReportBuffer.Capacity; i++)
            Assert.True(relay.TryKeyboard(HidReports.Keyboard()));
        Assert.False(relay.TryKeyboard(HidReports.Keyboard()));

        Assert.True(local);
        await relay.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(InputStopReason.Backpressure, relay.StopReason);
        Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task UnresponsiveSendTimesOutWithoutWaitingForReceiverToRestoreLocal()
    {
        var transport = new Transport { Send = token => Task.Delay(Timeout.Infinite, token) };
        var local = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var relay = new InputRelay(transport, ReceiverState.Ready, _ => local.TrySetResult());
        relay.TryMouse(1, 2, 0, 0);

        await local.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(relay.IsActive);
        await relay.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(InputStopReason.TransportTimeout, relay.StopReason);
    }

    [Fact]
    public async Task EvenATransportIgnoringCancellationCannotDelayLocalReturnOrOverlapRelease()
    {
        var sendGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport { Send = _ => sendGate.Task };
        var relay = new InputRelay(transport, ReceiverState.Ready, _ => { });
        relay.TryKeyboard(HidReports.Keyboard(0, 4));
        try
        {
            Assert.Equal(InputStopReason.TransportTimeout, await relay.Stopped.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.False(relay.IsActive);
            Assert.False(transport.ReleaseEntered.Task.IsCompleted);
            Assert.False(relay.Completion.IsCompleted);
        }
        finally { sendGate.TrySetResult(); }
        await relay.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(relay.Released);
    }

    [Fact]
    public async Task StaleQueuedInputIsNotReplayedAfterASlowSend()
    {
        var clock = new Clock();
        var sendGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport { Send = token => sendGate.Task.WaitAsync(token) };
        var relay = new InputRelay(transport, ReceiverState.Ready, _ => { }, clock);
        relay.TryKeyboard(HidReports.Keyboard(0, 4));
        await transport.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        relay.TryKeyboard(HidReports.Keyboard());
        clock.Advance();
        sendGate.SetResult();
        await relay.Completion.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(InputStopReason.Backpressure, relay.StopReason);
        Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task RelayMetricsCountCoalescedMovementAndAggregateSendLatency()
    {
        var clock = new Clock();
        var sendGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport { Send = _ => sendGate.Task };
        var relay = new InputRelay(transport, ReceiverState.Ready, _ => { }, clock);
        relay.TryMouse(1, 0, 0, 0);
        await transport.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        relay.TryMouse(2, 0, 0, 0);
        relay.TryMouse(3, 0, 0, 0);

        var pending = relay.Metrics;
        Assert.Equal(3, pending.MouseEvents);
        Assert.Equal(1, pending.CoalescedMouseEvents);

        relay.Stop(InputStopReason.ForceReturn);
        clock.Advance(17);
        sendGate.SetResult();
        await relay.Completion.WaitAsync(TimeSpan.FromSeconds(3));

        var metrics = relay.Metrics;
        Assert.Equal(1, metrics.ReportsSent);
        Assert.Equal(17, metrics.AverageSendMilliseconds);
        Assert.Equal(20, metrics.P95SendMilliseconds);
        Assert.Equal(0, metrics.MaximumQueueMilliseconds);
    }

    [Fact]
    public async Task RelayMetricsSummarizeMovementCadenceAndExcludePauses()
    {
        var clock = new Clock();
        var relay = new InputRelay(new Transport(), ReceiverState.Ready, _ => { }, clock);
        relay.TryMouse(1, 0, 0, 0);
        foreach (long gap in new long[] { 1, 8, 8, 8, 150, 40 })
        {
            clock.Advance(gap);
            if (gap == 8)
                relay.TryMouse(0, 0, 1, 0);
            relay.TryMouse(0, 1, 0, 0);
        }

        relay.Stop(InputStopReason.ForceReturn);
        await relay.Completion.WaitAsync(TimeSpan.FromSeconds(3));

        var metrics = relay.Metrics;
        Assert.Equal(3, metrics.WheelEvents);
        Assert.Equal(5, metrics.MovementIntervals);
        Assert.Equal(1, metrics.BurstMovementIntervals);
        Assert.Equal(8, metrics.P50MovementIntervalMilliseconds);
        Assert.Equal(50, metrics.P95MovementIntervalMilliseconds);
        Assert.Equal(40, metrics.MaximumMovementIntervalMilliseconds);
    }

    [Fact]
    public async Task PositioningJumpIsSplitAndNotMergedWithLaterMovement()
    {
        var clock = new Clock();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport { Send = token => gate.Task.WaitAsync(token) };
        var relay = new InputRelay(transport, ReceiverState.Ready, _ => { }, clock);

        Assert.True(relay.TryPositionAtEdge(200, 0));
        Assert.True(relay.TryMouse(-5, 0, 0, 0));
        await transport.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        gate.SetResult();
        while (relay.IsActive && transport.Sent.Count < 3)
            await Task.Delay(5);

        Assert.True(relay.IsActive);
        Assert.Equal(HidReports.Mouse(127, 0), transport.Sent[0].Data);
        Assert.Equal(HidReports.Mouse(73, 0), transport.Sent[1].Data);
        Assert.Equal(HidReports.Mouse(-5, 0), transport.Sent[2].Data);

        relay.Stop(InputStopReason.ForceReturn);
        await relay.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task PositioningJumpIsNotDiscardedAsStale()
    {
        var clock = new Clock();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport { Send = token => gate.Task.WaitAsync(token) };
        var relay = new InputRelay(transport, ReceiverState.Ready, _ => { }, clock);

        Assert.True(relay.TryPositionAtEdge(254, 0));
        await transport.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        clock.Advance();
        gate.SetResult();
        while (relay.IsActive && transport.Sent.Count < 2)
            await Task.Delay(5);

        Assert.True(relay.IsActive);
        relay.Stop(InputStopReason.ForceReturn);
        await relay.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task MovementQueuedBehindALongPositioningJumpIsNotStaleWhenItFinishes()
    {
        var clock = new Clock();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport { Send = token => gate.Task.WaitAsync(token) };
        var relay = new InputRelay(transport, ReceiverState.Ready, _ => { }, clock);

        Assert.True(relay.TryPositionAtEdge(254, 0));
        Assert.True(relay.TryMouse(-5, 0, 0, 0));
        await transport.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        clock.Advance(2000);
        gate.SetResult();
        while (relay.IsActive && transport.Sent.Count < 3)
            await Task.Delay(5);

        Assert.True(relay.IsActive);
        Assert.Equal(HidReports.Mouse(-5, 0), transport.Sent[2].Data);
        relay.Stop(InputStopReason.ForceReturn);
        await relay.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    private sealed class Clock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);
        public void Advance(long milliseconds = 1000) => Interlocked.Add(ref _timestamp, milliseconds);
    }

    private sealed class Transport : IInputTransport
    {
        public Func<CancellationToken, Task> Send { get; init; } = _ => Task.CompletedTask;
        public Func<CancellationToken, Task> Release { get; init; } = _ => Task.CompletedTask;
        public List<InputReport> Sent { get; } = [];
        public TaskCompletionSource SendEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task SendAsync(InputReport report, CancellationToken cancellationToken)
        {
            Sent.Add(report);
            SendEntered.TrySetResult();
            return Send(cancellationToken);
        }

        public async Task<bool> ReleaseAsync(CancellationToken cancellationToken)
        {
            ReleaseEntered.TrySetResult();
            await Release(cancellationToken);
            return true;
        }
    }
}
