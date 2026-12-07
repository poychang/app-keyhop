using KeyHop.Core;

namespace KeyHop.Platform;

// User-facing failure: the message is already safe and understandable to show as-is.
public sealed class KeyHopException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record ReceiverInfo(
    string Id, string Name, bool Paired, string Connection, bool Keyboard, bool Mouse,
    bool Authorized, bool Remembered, bool DuplicateName)
{
    public bool ChannelsReady => Paired && Keyboard && Mouse;
}

public sealed record ServiceSnapshot(bool Running, ConnectionSummary Summary, ConnectionInputs Inputs)
{
    public static ServiceSnapshot Stopped { get; } = new(false,
        new(ConnectionLevel.Unavailable, "KeyHop 尚未啟用", "啟用後才會開始藍牙廣播；輸入維持在 Windows。", false),
        new(true, false, false, ReceiverState.Unavailable, false, false));

    public bool Remote => Inputs.Remote;
    public bool Authorized => Inputs.Authorized;
}

// The single entry point the UI uses. Nothing here starts Bluetooth, hooks or authorizes until the caller asks.
public sealed class KeyHopService : IAsyncDisposable
{
    private readonly RememberedReceiver _store;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AppSettings _settings;
    private GattHidPeripheral? _peripheral;
    private WindowsInputBridge? _bridge;
    private ConnectionMonitor? _monitor;
    private volatile ServiceSnapshot _snapshot = ServiceSnapshot.Stopped;

    public KeyHopService(AppSettings settings)
    {
        _settings = settings;
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(folder))
            throw new KeyHopException("無法取得目前使用者的本機設定目錄；不會將裝置記錄寫入共用位置。");
        _store = new(Path.Combine(folder, "KeyHop", "receiver.dat"));
    }

    public ServiceSnapshot Snapshot => _snapshot;
    public bool IsRunning => Volatile.Read(ref _bridge) is not null;

    // Raised on pool or input threads; handlers must hand off to their own thread and never block.
    public event Action<ServiceSnapshot>? SnapshotChanged;
    public event Action? OpenRequested;
    public event Action? QuitRequested;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_bridge is not null)
                return;
            await GuardAsync("啟用 KeyHop", cancellationToken, async () =>
            {
                await WaitForKeysReleasedAsync(cancellationToken);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    await AdapterCheck.VerifyAsync(timeout.Token);
                }
                var peripheral = await GattHidPeripheral.CreateAsync(cancellationToken);
                try
                {
                    await peripheral.StartAsync(cancellationToken);
                    var bridge = await WindowsInputBridge.StartAsync(peripheral, cancellationToken, _settings.Shortcuts);
                    try
                    {
                        ApplyToBridge(bridge, _settings);
                        bridge.OpenRequested += () => OpenRequested?.Invoke();
                        bridge.QuitRequested += () => QuitRequested?.Invoke();
                        bridge.AuthorizeRequested += () => _ = Task.Run(() => AuthorizeRememberedAsync(CancellationToken.None));
                        var monitor = new ConnectionMonitor(peripheral, bridge, LoadRemembered);
                        monitor.Evaluated += (summary, inputs) => Publish(new(true, summary, inputs));
                        _monitor = monitor;
                    }
                    catch
                    {
                        await bridge.DisposeAsync();
                        throw;
                    }
                    _peripheral = peripheral;
                    _bridge = bridge;
                }
                catch
                {
                    await peripheral.DisposeAsync();
                    throw;
                }
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var monitor = Interlocked.Exchange(ref _monitor, null);
            var bridge = Interlocked.Exchange(ref _bridge, null);
            var peripheral = Interlocked.Exchange(ref _peripheral, null);
            bridge?.ReturnLocal(InputStopReason.Stopped);
            Exception? failure = null;
            foreach (var disposable in new IAsyncDisposable?[] { monitor, bridge, peripheral })
            {
                try
                {
                    if (disposable is not null)
                        await disposable.DisposeAsync();
                }
                catch (Exception exception)
                {
                    failure ??= exception;
                }
            }
            Publish(ServiceSnapshot.Stopped);
            if (failure is ProbeFailure probe)
                throw new KeyHopException(probe.Message, probe);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ReceiverInfo>> RefreshReceiversAsync(CancellationToken cancellationToken)
    {
        var peripheral = _peripheral;
        return await GuardAsync("讀取接收端清單", cancellationToken, async () =>
        {
            byte[]? remembered = LoadRemembered();
            IReadOnlyList<ReceiverCandidate> candidates = peripheral is null
                ? await GattHidPeripheral.GetPairedReceiversAsync(cancellationToken)
                : await peripheral.RefreshReceiversAsync(cancellationToken);
            return candidates.Select(c => new ReceiverInfo(c.Id, c.Name, c.Paired, c.ConnectionDescription, c.Keyboard, c.Mouse,
                peripheral?.IsAuthorized(c) == true,
                remembered is not null && RememberedReceiver.Matches(remembered, c.Id),
                candidates.Count(o => StringComparer.OrdinalIgnoreCase.Equals(o.Name, c.Name)) > 1)).ToList();
        });
    }

    // Authorization is always an explicit user action on a specific, listed receiver.
    public Task AuthorizeAsync(string receiverId, CancellationToken cancellationToken) =>
        RunWithLocalInputAsync("接收端授權", cancellationToken, (peripheral, _) =>
            peripheral.AuthorizeAsync(receiverId, LoadRemembered(), cancellationToken));

    public Task AuthorizeRememberedAsync(CancellationToken cancellationToken) =>
        RunWithLocalInputAsync("接收端授權", cancellationToken, async (peripheral, bridge) =>
        {
            byte[] remembered = LoadRemembered() ?? throw new ProbeFailure("尚未記住接收端。請先在配對頁面核對並授權，再選擇記住。");
            await peripheral.AuthorizeRememberedAsync(remembered, cancellationToken);
            bridge.UpdateStatus(null, new($"已授權 iPad。輸入仍在 Windows，由邊緣推出或 {bridge.Shortcuts.ToggleText} 才會切換。", false));
        });

    public Task RememberAsync(CancellationToken cancellationToken) =>
        RunWithLocalInputAsync("記住接收端", cancellationToken, (peripheral, _) =>
            peripheral.RememberAsync(_store, cancellationToken));

    // Clears the session authorization and the saved receiver; the Windows Bluetooth pairing is left untouched.
    public async Task ForgetAsync(CancellationToken cancellationToken)
    {
        if (_peripheral is null)
        {
            await GuardAsync("移除接收端記錄", cancellationToken, () =>
            {
                ClearRemembered();
                return Task.CompletedTask;
            });
            return;
        }
        await RunWithLocalInputAsync("移除接收端記錄", cancellationToken, async (peripheral, _) =>
        {
            try
            {
                if (peripheral.HasAuthorization)
                    await peripheral.ReleaseAsync();
            }
            finally
            {
                peripheral.Forget();
                ClearRemembered();
            }
        });
    }

    public void ReturnToWindows() => _bridge?.ReturnLocal();

    public string EdgeDiagnostics() => _bridge?.EdgeDiagnostics() ?? "尚未啟用；沒有邊緣診斷資料。";

    public async Task ApplySettingsAsync(AppSettings settings)
    {
        if (settings.Validate() is { } error)
            throw new KeyHopException(error);
        var bridge = _bridge;
        if (bridge is not null)
        {
            try
            {
                ApplyToBridge(bridge, settings);
                if (bridge.Shortcuts != settings.Shortcuts)
                    await bridge.SetShortcutsAsync(settings.Shortcuts);
            }
            catch (ProbeFailure failure)
            {
                throw new KeyHopException(failure.Message, failure);
            }
            catch (TimeoutException)
            {
                throw new KeyHopException("套用快捷鍵逾時。輸入橋接仍使用原本的快捷鍵。");
            }
        }
        _settings = settings;
        bridge?.UpdateStatus(null);
        _monitor?.Wake();
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync(); }
        finally { _gate.Dispose(); }
    }

    private static void ApplyToBridge(WindowsInputBridge bridge, AppSettings settings)
    {
        bridge.SetEdge(settings.Edge switch
        {
            EdgeMode.Left => InputEdge.Left,
            EdgeMode.Right => InputEdge.Right,
            _ => null
        });
        bridge.SetReceiverHeight(settings.ReceiverHeight);
        bridge.SetEntryPlacement(settings.Entry);
    }

    private void Publish(ServiceSnapshot snapshot)
    {
        _snapshot = snapshot;
        SnapshotChanged?.Invoke(snapshot);
    }

    private async Task RunWithLocalInputAsync(string operation, CancellationToken cancellationToken,
        Func<GattHidPeripheral, WindowsInputBridge, Task> action)
    {
        var peripheral = _peripheral;
        var bridge = _bridge;
        if (peripheral is null || bridge is null)
            throw new KeyHopException("請先啟用 KeyHop。");
        try
        {
            await GuardAsync(operation, cancellationToken, async () =>
            {
                // Keyboard and mouse stay on Windows while the receiver or its authorization changes.
                using var inputOperation = await bridge.PauseAsync();
                try
                {
                    await action(peripheral, bridge);
                }
                catch (Exception exception) when (exception is not ProbeFailure)
                {
                    peripheral.Forget();
                    throw;
                }
            });
        }
        finally
        {
            _monitor?.Wake();
        }
    }

    private static async Task WaitForKeysReleasedAsync(CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (WindowsInputBridge.PhysicalKeysReleased())
                return;
            await Task.Delay(150, cancellationToken);
        }
        throw new ProbeFailure("啟用前請先放開全部按鍵與滑鼠按鈕，再重試。");
    }

    private byte[]? LoadRemembered()
    {
        try { return _store.Load(); }
        catch (Exception ex) when (ProbeErrors.IsStorageFailure(ex))
        {
            throw new ProbeFailure($"無法讀取接收端記錄（HRESULT 0x{ex.HResult:X8}）。請檢查個人設定目錄權限，或移除已記住的接收端。");
        }
    }

    private void ClearRemembered()
    {
        try { _store.Clear(); }
        catch (Exception ex) when (ProbeErrors.IsStorageFailure(ex))
        {
            throw new ProbeFailure($"無法移除接收端記錄（HRESULT 0x{ex.HResult:X8}）。請檢查個人設定目錄的寫入權限。");
        }
    }

    private static async Task GuardAsync(string operation, CancellationToken cancellationToken, Func<Task> action) =>
        await GuardAsync<object?>(operation, cancellationToken, async () =>
        {
            await action();
            return null;
        });

    private static async Task<T> GuardAsync<T>(string operation, CancellationToken cancellationToken, Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (ProbeFailure failure)
        {
            throw new KeyHopException(failure.Message, failure);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new KeyHopException($"{operation}逾時。本機輸入仍留在 Windows；請確認藍牙與 iPad 狀態後再試。");
        }
        catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
        {
            string detail = exception is System.ComponentModel.Win32Exception native
                ? $"Win32 {native.NativeErrorCode}：{native.Message}"
                : $"HRESULT 0x{exception.HResult:X8}";
            throw new KeyHopException($"{operation}失敗（{detail}）。本機輸入仍留在 Windows。", exception);
        }
    }
}
