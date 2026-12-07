using KeyHop.Core;

namespace KeyHop.Platform;

// Keeps the tray in step with the receiver: it only reports state and never authorizes or routes input.
internal sealed class ConnectionMonitor : IAsyncDisposable
{
    private static readonly TimeSpan Fallback = TimeSpan.FromSeconds(5);
    private readonly GattHidPeripheral _peripheral;
    private readonly WindowsInputBridge _bridge;
    private readonly Func<byte[]?> _loadRemembered;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly Task _loop;
    private ConnectionSummary? _previous;
    private string? _storageWarning;

    // Raised on a pool thread after every evaluation; handlers must not block.
    public event Action<ConnectionSummary, ConnectionInputs>? Evaluated;

    public ConnectionMonitor(GattHidPeripheral peripheral, WindowsInputBridge bridge, Func<byte[]?> loadRemembered)
    {
        _peripheral = peripheral;
        _bridge = bridge;
        _loadRemembered = loadRemembered;
        _peripheral.StateChanged += Wake;
        _bridge.StateChanged += Wake;
        _loop = Task.Run(RunAsync);
    }

    public void Wake()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* A refresh is already pending; wake-ups coalesce. */ }
    }

    public async ValueTask DisposeAsync()
    {
        _peripheral.StateChanged -= Wake;
        _bridge.StateChanged -= Wake;
        await _stop.CancelAsync();
        try { await _loop; }
        catch (OperationCanceledException) { }
        _stop.Dispose();
    }

    private async Task RunAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            ConnectionSummary summary;
            ConnectionInputs inputs;
            try
            {
                (summary, inputs) = await EvaluateAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is OperationCanceledException or ProbeFailure ||
                ProbeErrors.IsPlatformFailure(exception))
            {
                summary = new(ConnectionLevel.Waiting, "輸入目的地：Windows；暫時無法確認接收端狀態",
                    $"狀態檢查失敗（HRESULT 0x{exception.HResult:X8}）；輸入留在 Windows。", false);
                inputs = new(_bridge.IsAvailable, _bridge.IsRemote, _peripheral.HasAuthorization,
                    ReceiverState.AwaitingChannels, false, false, _bridge.Shortcuts);
            }
            var notice = ConnectionSummary.Notify(_previous, summary);
            if (_previous?.Headline != summary.Headline)
                Console.WriteLine($"狀態：{summary.Headline}。{summary.Detail}");
            _previous = summary;
            _bridge.UpdateStatus(summary, notice);
            Evaluated?.Invoke(summary, inputs);
            try
            {
                await _wake.WaitAsync(Fallback, token);
                // Subscription changes arrive in bursts; let them settle before querying Windows.
                await Task.Delay(300, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<(ConnectionSummary Summary, ConnectionInputs Inputs)> EvaluateAsync(CancellationToken cancellationToken)
    {
        bool remote = _bridge.IsRemote;
        bool authorized = remote || _peripheral.HasAuthorization;
        // While routing, Windows is not queried so the receiver link is left to the relay.
        var state = remote ? ReceiverState.Ready : await _peripheral.GetStateAsync(cancellationToken);
        byte[]? remembered = LoadRemembered();
        bool rememberedReady = !authorized && remembered is not null && state != ReceiverState.Unavailable &&
            await _peripheral.IsRememberedReceiverReadyAsync(remembered, cancellationToken);
        var inputs = new ConnectionInputs(_bridge.IsAvailable, remote, authorized, state, remembered is not null,
            rememberedReady, _bridge.Shortcuts);
        return (ConnectionSummary.Create(inputs), inputs);
    }

    private byte[]? LoadRemembered()
    {
        try
        {
            var record = _loadRemembered();
            _storageWarning = null;
            return record;
        }
        catch (ProbeFailure exception)
        {
            if (_storageWarning != exception.Message)
                Console.Error.WriteLine($"警告：{exception.Message}");
            _storageWarning = exception.Message;
            return null;
        }
    }
}
