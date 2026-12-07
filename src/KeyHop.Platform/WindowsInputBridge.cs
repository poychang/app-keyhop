using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KeyHop.Core;

namespace KeyHop.Platform;

internal sealed class WindowsInputBridge : IAsyncDisposable
{
    private const string WindowClassName = "KeyHop.InputBridge";
    private const uint BeginEntry = 0x8001, EntryReady = 0x8002, RestoreLocal = 0x8003, ApplyShortcuts = 0x8004,
        TrayUpdate = 0x8010, Close = 0x0010;
    private const int SurfaceRadius = 32;
    private static WindowsInputBridge? _current;
    private readonly GattHidPeripheral? _peripheral;
    private readonly bool _verifyOnly;
    private readonly object _switchGate = new();
    private readonly InputCaptureState _capture = new();
    private readonly EdgeSwitchTracker _edgeSwitch = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;
    private Task _monitor = Task.CompletedTask;
    private Task _entry = Task.CompletedTask;
    private Task _observing = Task.CompletedTask;
    private CancellationTokenRegistration _cancellation;
    private InputRelay? _relay;
    private GattHidPeripheral.InputTarget? _target;
    private GattHidPeripheral.InputTarget? _pendingTarget;
    private Exception? _failure;
    private string? _failureCause;
    private nint _window;
    private nint _surface;
    private long _heartbeat;
    private long _ignoredHorizontalWheel;
    private int _generation;
    private int _pendingGeneration;
    private int _selectedEdge = (int)InputEdge.Left;
    private int _autoEdge = 1;
    private int _receiverHeight = EdgeSwitchTracker.DefaultReceiverHeight;
    private int _entryPlacement = (int)EntryPlacement.Direct;
    private long _gatedRawEvents;
    private int _localOperations;
    private int _disposed;
    private bool _threadStarted;
    private volatile bool _stopping;
    private volatile bool _hookFailed;
    private bool _movingCursor;
    private bool _cursorParked;
    private bool _surfaceShown;
    private NativeInput.Point _savedCursor;
    private NativeInput.Point _anchor;
    private InputEdge? _pendingEntryEdge;
    private NativeInput.Point? _pendingEntryCursor;
    private InputEdge _activeEntryEdge;
    private int _snapToEntryEdge;
    private TrayIcon? _tray;
    private readonly object _trayGate = new();
    private ConnectionSummary _traySummary = ConnectionSummary.Create(
        new(true, false, false, ReceiverState.AwaitingAuthorization, false, false));
    private StatusNotice? _trayNotice;
    private uint _taskbarCreated;
    private bool _trayAddedAtStart;
    private bool _toggleHotkey, _returnHotkey;
    private PendingShortcuts? _pendingShortcuts;
    private WindowsInputBridge(GattHidPeripheral? peripheral, bool verifyOnly)
    {
        _peripheral = peripheral;
        _verifyOnly = verifyOnly;
        _thread = new Thread(RunMessageLoop) { IsBackground = true, Name = "KeyHop input hooks" };
    }

    public bool IsRemote => Volatile.Read(ref _relay)?.IsActive == true;
    public bool IsAvailable => !_stopping && !_hookFailed;
    // In automatic mode this is the edge used last, which Ctrl+Alt+F9 reuses.
    public InputEdge SelectedEdge => (InputEdge)Volatile.Read(ref _selectedEdge);
    public bool AutoEdge => Volatile.Read(ref _autoEdge) != 0;
    public int ReceiverHeight => Volatile.Read(ref _receiverHeight);
    public EntryPlacement EntryPlacementMode => (EntryPlacement)Volatile.Read(ref _entryPlacement);
    public ShortcutSettings Shortcuts => _capture.Shortcuts;

    public void SetEntryPlacement(EntryPlacement placement) => Volatile.Write(ref _entryPlacement, (int)placement);

    // Raised on the input thread or a pool thread; handlers must return quickly and never block.
    public event Action? AuthorizeRequested;
    public event Action? OpenRequested;
    public event Action? QuitRequested;
    public event Action? StateChanged;

    // Registration happens on the message thread; the hook keeps the old keys until the new ones are registered.
    public Task SetShortcutsAsync(ShortcutSettings shortcuts)
    {
        if (shortcuts.Validate() is { } error)
            throw new ProbeFailure(error);
        if (Volatile.Read(ref _window) == 0)
        {
            _capture.SetShortcuts(shortcuts);
            return Task.CompletedTask;
        }
        var pending = new PendingShortcuts(shortcuts);
        if (Interlocked.CompareExchange(ref _pendingShortcuts, pending, null) is not null)
            throw new ProbeFailure("快捷鍵設定正在套用，請稍候再試。");
        if (NativeInput.PostMessage(_window, ApplyShortcuts, 0, 0) == 0)
        {
            Interlocked.Exchange(ref _pendingShortcuts, null);
            throw new ProbeFailure("無法通知輸入執行緒套用快捷鍵。");
        }
        return pending.Completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class PendingShortcuts(ShortcutSettings settings)
    {
        public ShortcutSettings Settings { get; } = settings;
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public void UpdateStatus(ConnectionSummary? summary, StatusNotice? notice = null)
    {
        lock (_trayGate)
        {
            if (summary is not null)
                _traySummary = summary;
            if (notice is not null)
                _trayNotice = notice;
        }
        // Tray refreshes are cosmetic: a failed post must not disable the input bridge the way Post does.
        nint window = Volatile.Read(ref _window);
        if (window != 0)
            _ = NativeInput.PostMessage(window, TrayUpdate, 0, 0);
    }

    public void SetReceiverHeight(int counts)
    {
        if (counts is < EdgeSwitchTracker.MinimumReceiverHeight or > EdgeSwitchTracker.MaximumReceiverHeight)
            throw new ProbeFailure($"ipad-height 須為 {EdgeSwitchTracker.MinimumReceiverHeight} 到 {EdgeSwitchTracker.MaximumReceiverHeight} 的整數。");
        Volatile.Write(ref _receiverHeight, counts);
    }

    public void SetEdge(InputEdge? edge)
    {
        if (edge is { } value && value is not (InputEdge.Left or InputEdge.Right))
            throw new ArgumentOutOfRangeException(nameof(edge));
        if (IsRemote)
            throw new ProbeFailure("請先返回 Windows，再變更切換邊緣。");
        if (edge is { } fixedEdge)
            Interlocked.Exchange(ref _selectedEdge, (int)fixedEdge);
        Volatile.Write(ref _autoEdge, edge is null ? 1 : 0);
        _edgeSwitch.ResetLocalPush();
        _edgeSwitch.ResetDiagnostics();
        Interlocked.Exchange(ref _gatedRawEvents, 0);
    }

    public string EdgeDiagnostics()
    {
        var d = _edgeSwitch.Diagnostics;
        string side = AutoEdge ? "左右（自動）" : SelectedEdge == InputEdge.Left ? "左" : "右";
        string direction = AutoEdge ? "往外" : $"朝{side}";
        string closest = d.ClosestEdgeDistance is { } distance ? $"{distance} 像素" : "無資料";
        return $"邊緣診斷（僅計數與距離，不含座標軌跡）：目前邊緣 {side}；桌面範圍 {d.VirtualLeft}～{d.VirtualRight}；" +
            $"滑鼠原始事件 {d.RawEvents}、{direction}移動 {d.OutwardEvents}、其中游標位於邊緣 {d.OutwardEdgeEvents}、" +
            $"{direction}推動時距邊緣最近 {closest}、游標跳動 {d.CursorJumps}、" +
            $"邊緣處往回移動而歸零 {d.InwardResets}、沿邊位移超限而歸零 {d.LateralResets}、" +
            $"因按鍵未放開或遠端中略過 {Interlocked.Read(ref _gatedRawEvents)}、成功切換 {d.Entries}。";
    }

    public static async Task<WindowsInputBridge> StartAsync(GattHidPeripheral peripheral, CancellationToken cancellationToken,
        ShortcutSettings? shortcuts = null)
    {
        var bridge = new WindowsInputBridge(peripheral, verifyOnly: false);
        if (shortcuts is { } configured)
            bridge._capture.SetShortcuts(configured);
        await bridge.StartCoreAsync(cancellationToken);
        var active = bridge.Shortcuts;
        Console.WriteLine($"邊緣切換已啟用。預設自動偵測：從桌面最左或最右側持續推出即進入 iPad；{active.ToggleText} 可手動切換，{active.ReturnText} 強制返回。");
        return bridge;
    }

    public static async Task VerifyAsync(CancellationToken cancellationToken)
    {
        await using var bridge = new WindowsInputBridge(null, verifyOnly: true);
        await bridge.StartCoreAsync(cancellationToken);
        await bridge._finished.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        await bridge.VerifyMouseRoutingAsync(cancellationToken);
        Console.WriteLine(bridge._trayAddedAtStart
            ? "Win32 隱藏視窗、隱藏捲動捕捉層、系統匣圖示（已加入並移除）、訊息迴圈與合成滑鼠／側鍵／滾輪轉送驗證成功。未安裝 Hook、註冊快捷鍵、顯示視窗、移動游標或啟動藍牙。"
            : "Win32 隱藏視窗、隱藏捲動捕捉層、訊息迴圈與合成滑鼠／側鍵／滾輪轉送驗證成功；系統匣圖示資源已建立，但此工作階段找不到通知區，圖示未加入。未安裝 Hook、註冊快捷鍵、顯示視窗、移動游標或啟動藍牙。");
    }

    private async Task VerifyMouseRoutingAsync(CancellationToken cancellationToken)
    {
        // Synthetic events must not depend on the shared desktop's live cursor position.
        _anchor = new() { X = 1000000, Y = 1000000 };
        foreach (var (x, y) in new[] { (12, -7), (-9, 14) })
        {
            var transport = new VerificationTransport();
            var relay = new InputRelay(transport, ReceiverState.Ready, _ => { });
            Volatile.Write(ref _relay, relay);
            try
            {
                var movement = new NativeInput.MouseData
                {
                    Position = new() { X = _anchor.X + x, Y = _anchor.Y + y }
                };
                if (!HandleMouse(new() { Position = _anchor }, 0x0200) || !relay.IsActive ||
                    !HandleMouse(movement, 0x0200) || !relay.IsActive)
                    throw new ProbeFailure("合成滑鼠轉送驗證失敗：正常位移被判定為 Hook 失效。");
                var report = await transport.Sent.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                if (report.Kind != InputReportKind.Mouse || !report.Data.AsSpan().SequenceEqual(HidReports.Mouse(x, y)))
                    throw new ProbeFailure("合成滑鼠轉送驗證失敗：停放事件或相對位移報告不正確。");
                ReturnLocal();
                if (HandleMouse(movement, 0x0200))
                    throw new ProbeFailure("合成滑鼠轉送驗證失敗：返回後仍攔截本機移動。");
            }
            finally
            {
                relay.Stop(InputStopReason.Stopped);
                await relay.Completion.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                Volatile.Write(ref _relay, null);
            }
        }
        await VerifyWheelRoutingAsync(cancellationToken);
        await VerifyExtraButtonRoutingAsync(cancellationToken);
    }

    private async Task VerifyExtraButtonRoutingAsync(CancellationToken cancellationToken)
    {
        foreach (var (xButton, mask) in new[] { (1u, (byte)8), (2u, (byte)16) })
        {
            var transport = new VerificationTransport();
            var relay = new InputRelay(transport, ReceiverState.Ready, _ => { });
            Volatile.Write(ref _relay, relay);
            try
            {
                var data = new NativeInput.MouseData { Position = _anchor, Data = xButton << 16 };
                if (!HandleMouse(data, 0x020B) || !relay.IsActive)
                    throw new ProbeFailure("合成側鍵轉送驗證失敗：上一頁／下一頁鍵未被攔截或使接收端停止。");
                var report = await transport.Sent.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                if (report.Kind != InputReportKind.Mouse || !report.Data.AsSpan().SequenceEqual(HidReports.Mouse(buttons: mask)))
                    throw new ProbeFailure("合成側鍵轉送驗證失敗：第 4／5 鍵報告不正確。");
                if (!HandleMouse(data, 0x020C) || !relay.IsActive)
                    throw new ProbeFailure("合成側鍵轉送驗證失敗：側鍵放開未被攔截或使接收端停止。");
            }
            finally
            {
                relay.Stop(InputStopReason.Stopped);
                await relay.Completion.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                Volatile.Write(ref _relay, null);
            }
        }
    }

    private async Task VerifyWheelRoutingAsync(CancellationToken cancellationToken)
    {
        var transport = new VerificationTransport();
        var relay = new InputRelay(transport, ReceiverState.Ready, _ => { });
        Volatile.Write(ref _relay, relay);
        try
        {
            var horizontal = new NativeInput.MouseData { Position = _anchor, Data = 120u << 16 };
            if (!HandleMouse(horizontal, 0x020E) || !relay.IsActive || transport.Sent.Task.IsCompleted ||
                Interlocked.Read(ref _ignoredHorizontalWheel) != 1)
                throw new ProbeFailure("合成滾輪轉送驗證失敗：水平捲動未被略過或使接收端停止。");
            var vertical = new NativeInput.MouseData { Position = _anchor, Data = 120u << 16 };
            if (!HandleMouse(vertical, 0x020A) || !relay.IsActive)
                throw new ProbeFailure("合成滾輪轉送驗證失敗：垂直滾輪未被攔截。");
            var report = await transport.Sent.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            if (report.Kind != InputReportKind.Mouse || !report.Data.AsSpan().SequenceEqual(HidReports.Mouse(wheel: 1)))
                throw new ProbeFailure("合成滾輪轉送驗證失敗：垂直滾輪報告不正確。");
        }
        finally
        {
            relay.Stop(InputStopReason.Stopped);
            await relay.Completion.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            Volatile.Write(ref _relay, null);
        }
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _current, this, null) is not null)
            throw new ProbeFailure("此程序已有輸入橋接。");
        if (_peripheral is not null)
            _peripheral.InputUnavailable += ReceiverUnavailable;
        _cancellation = cancellationToken.Register(Stop);
        try
        {
            _thread.Start();
            _threadStarted = true;
            await _started.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        }
        catch
        {
            try { await DisposeAsync(); }
            catch (ProbeFailure cleanup) { Console.Error.WriteLine($"警告：{cleanup.Message}"); }
            throw;
        }
    }

    public void ReturnLocal(InputStopReason reason = InputStopReason.ForceReturn)
    {
        lock (_switchGate)
        {
            Interlocked.Increment(ref _generation);
            Volatile.Read(ref _relay)?.Stop(reason);
        }
        Post(RestoreLocal);
    }

    private void ReceiverUnavailable() => ReturnLocal(InputStopReason.ReceiverUnavailable);

    public async Task EnsureLocalAsync()
    {
        ReturnLocal();
        try
        {
            await Task.WhenAll(_entry, _observing).WaitAsync(TimeSpan.FromSeconds(4));
        }
        catch (TimeoutException)
        {
            throw new ProbeFailure("Windows 輸入已恢復，但上一批遠端報告尚未結束。請重新啟動 KeyHop 後再試；暫不允許更換接收端或傳送其他報告。");
        }
    }

    public async Task<IDisposable> PauseAsync()
    {
        lock (_switchGate)
            _localOperations++;
        try
        {
            await EnsureLocalAsync();
            return new LocalOperation(this);
        }
        catch
        {
            FinishLocalOperation();
            throw;
        }
    }

    private void FinishLocalOperation()
    {
        lock (_switchGate)
        {
            _localOperations--;
            Interlocked.Increment(ref _generation);
        }
        Post(RestoreLocal);
    }

    private void Stop()
    {
        _stopping = true;
        ReturnLocal(InputStopReason.Stopped);
        Post(Close);
    }

    private bool Post(uint message, nuint wParam = 0)
    {
        nint window = Volatile.Read(ref _window);
        if (window == 0)
            return false;
        if (NativeInput.PostMessage(window, message, wParam, 0) != 0)
            return true;
        _hookFailed = true;
        if (Interlocked.CompareExchange(ref _failure, NativeInput.Error("喚醒輸入訊息迴圈"), null) is null)
            Volatile.Write(ref _failureCause, "無法喚醒輸入訊息迴圈");
        Volatile.Read(ref _relay)?.Stop(InputStopReason.HookFailure);
        return false;
    }

    private unsafe void RunMessageLoop()
    {
        nint keyboard = 0, mouse = 0, previousDpi = 0, module = 0;
        bool registered = false, rawInputRegistered = false;
        bool sessionNotifications = false, timer = false, ownsMutex = false;
        using var mutex = new Mutex(false, @"Local\KeyHop.InputBridge");
        try
        {
            if (!_verifyOnly)
            {
                try { ownsMutex = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { ownsMutex = true; }
                if (!ownsMutex)
                    throw new ProbeFailure("已有另一個 KeyHop 輸入橋接程序在執行。請先結束該程序。");
                if (!NativeInput.IsDefaultInputDesktop())
                    throw new ProbeFailure("只能在目前使用者的一般互動桌面啟動輸入橋接。");
            }
            if (sizeof(NativeInput.KeyboardData) != 24 || sizeof(NativeInput.MouseData) != 32 ||
                sizeof(NativeInput.RawInputDevice) != 16 || sizeof(NativeInput.RawInputHeader) != 24 ||
                sizeof(NativeInput.RawMouse) != 24 || sizeof(NativeInput.RawInput) != 48 ||
                sizeof(NativeInput.Message) != 48 || sizeof(NativeInput.WindowClass) != 80)
                throw new ProbeFailure("Win32 輸入結構大小不符；此發佈僅支援 Windows x64。");
            previousDpi = NativeInput.SetThreadDpiAwarenessContext(-4);
            if (previousDpi == 0)
                throw NativeInput.Error("設定輸入執行緒 DPI");
            module = NativeInput.GetModuleHandle(null);
            fixed (char* name = WindowClassName)
            {
                var windowClass = new NativeInput.WindowClass
                {
                    Size = (uint)sizeof(NativeInput.WindowClass),
                    Procedure = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint>)&WindowProcedure,
                    Instance = module,
                    ClassName = name
                };
                if (NativeInput.RegisterClass(windowClass) == 0)
                    throw NativeInput.Error("註冊輸入視窗類別");
            }
            registered = true;
            _window = NativeInput.CreateWindow(0, WindowClassName, "", 0x80000000,
                0, 0, 0, 0, 0, 0, module, 0);
            if (_window == 0)
                throw NativeInput.Error("建立輸入訊息視窗");
            // Topmost, tool, layered and no-activate; it must stay hit-testable, so never WS_EX_TRANSPARENT.
            _surface = NativeInput.CreateWindow(0x08080088, WindowClassName, "", 0x80000000,
                0, 0, 0, 0, 0, 0, module, 0);
            if (_surface == 0)
                throw NativeInput.Error("建立捲動捕捉層");
            // Alpha 0 would let hit-testing fall through to the application underneath.
            if (NativeInput.SetLayeredWindowAttributes(_surface, 0, 1, 2) == 0)
                throw NativeInput.Error("設定捲動捕捉層透明度");
            if (_verifyOnly && NativeInput.SetWindowPos(_surface, -1, 0, 0, 2 * SurfaceRadius, 2 * SurfaceRadius, 0x0010) == 0)
                throw NativeInput.Error("配置隱藏的捲動捕捉層");
            _taskbarCreated = NativeInput.RegisterWindowMessage("TaskbarCreated");
            ConnectionSummary initial;
            lock (_trayGate)
                initial = _traySummary;
            _tray = TrayIcon.Create(_window, initial);
            _trayAddedAtStart = _tray.Added;
            if (!_tray.Added && !_verifyOnly)
                _ = Task.Run(() => Console.Error.WriteLine("警告：目前找不到工作列通知區，系統匣圖示尚未顯示；Explorer 重新啟動後會自動重試。輸入橋接不受影響。"));

            if (!_verifyOnly && !_stopping)
            {
                if (!PhysicalKeysReleased())
                    throw new ProbeFailure("啟動橋接前請先放開全部按鍵與滑鼠按鈕，再重試。");
                var rawMouse = new NativeInput.RawInputDevice
                {
                    UsagePage = 1,
                    Usage = 2,
                    Flags = 0x0100,
                    Target = _window
                };
                if (NativeInput.RegisterRawInputDevices(&rawMouse, 1, (uint)sizeof(NativeInput.RawInputDevice)) == 0)
                    throw NativeInput.Error("註冊滑鼠原始輸入");
                rawInputRegistered = true;
                var shortcuts = _capture.Shortcuts;
                if (NativeInput.RegisterHotKey(_window, 1, 0x4003, (uint)shortcuts.ToggleVirtualKey) == 0)
                    throw NativeInput.Error($"註冊 {shortcuts.ToggleText}，快捷鍵可能已被占用");
                _toggleHotkey = true;
                if (NativeInput.RegisterHotKey(_window, 2, 0x4003, (uint)shortcuts.ReturnVirtualKey) == 0)
                    throw NativeInput.Error($"註冊 {shortcuts.ReturnText}，快捷鍵可能已被占用");
                _returnHotkey = true;
                if (NativeInput.WTSRegisterSessionNotification(_window, 0) == 0)
                    throw NativeInput.Error("註冊鎖定與工作階段通知");
                sessionNotifications = true;
                keyboard = NativeInput.SetHook(13,
                    (nint)(delegate* unmanaged[Stdcall]<int, nuint, nint, nint>)&KeyboardHook, module, 0);
                if (keyboard == 0)
                    throw NativeInput.Error("安裝鍵盤 Hook");
                mouse = NativeInput.SetHook(14,
                    (nint)(delegate* unmanaged[Stdcall]<int, nuint, nint, nint>)&MouseHook, module, 0);
                if (mouse == 0)
                    throw NativeInput.Error("安裝滑鼠 Hook");
                if (NativeInput.SetTimer(_window, 1, 100, 0) == 0)
                    throw NativeInput.Error("建立輸入執行緒心跳");
                timer = true;
                Interlocked.Exchange(ref _heartbeat, Environment.TickCount64);
                _monitor = Task.Run(MonitorAsync);
            }
            _started.TrySetResult();
            if (_verifyOnly || _stopping)
                Post(Close);
            int result;
            while ((result = NativeInput.GetMessage(out var message, 0, 0, 0)) > 0)
            {
                NativeInput.TranslateMessage(message);
                NativeInput.DispatchMessage(message);
            }
            if (result < 0)
                throw NativeInput.Error("讀取輸入訊息");
        }
        catch (Exception exception)
        {
            RecordFailure(exception);
            _started.TrySetException(exception);
        }
        finally
        {
            _stopping = true;
            ReturnLocal(InputStopReason.Stopped);
            CheckCleanup(mouse == 0 || NativeInput.Unhook(mouse) != 0, "卸載滑鼠 Hook");
            CheckCleanup(keyboard == 0 || NativeInput.Unhook(keyboard) != 0, "卸載鍵盤 Hook");
            if (rawInputRegistered)
            {
                var rawMouse = new NativeInput.RawInputDevice { UsagePage = 1, Usage = 2, Flags = 1 };
                CheckCleanup(NativeInput.RegisterRawInputDevices(&rawMouse, 1,
                    (uint)sizeof(NativeInput.RawInputDevice)) != 0, "移除滑鼠原始輸入");
            }
            try { RestoreCursor(); }
            catch (Exception exception) { RecordFailure(exception); }
            CheckCleanup(!timer || NativeInput.KillTimer(_window, 1) != 0, "停止輸入心跳");
            CheckCleanup(!sessionNotifications || NativeInput.WTSUnRegisterSessionNotification(_window) != 0, "移除工作階段通知");
            CheckCleanup(!_returnHotkey || NativeInput.UnregisterHotKey(_window, 2) != 0, "移除強制返回快捷鍵");
            CheckCleanup(!_toggleHotkey || NativeInput.UnregisterHotKey(_window, 1) != 0, "移除切換快捷鍵");
            CheckCleanup(_surface == 0 || NativeInput.DestroyWindow(_surface) != 0, "移除捲動捕捉層");
            _surface = 0;
            _surfaceShown = false;
            try { _tray?.Dispose(); }
            catch (Exception exception) { RecordFailure(exception); }
            _tray = null;
            CheckCleanup(_window == 0 || NativeInput.DestroyWindow(_window) != 0, "移除輸入視窗");
            Volatile.Write(ref _window, 0);
            CheckCleanup(!registered || NativeInput.UnregisterClass(WindowClassName, module) != 0, "移除輸入視窗類別");
            CheckCleanup(previousDpi == 0 || NativeInput.SetThreadDpiAwarenessContext(previousDpi) != 0, "還原執行緒 DPI");
            if (ownsMutex)
                mutex.ReleaseMutex();
            Interlocked.CompareExchange(ref _current, null, this);
            _finished.TrySetResult();
        }
    }

    private void CheckCleanup(bool success, string operation)
    {
        if (!success)
            RecordFailure(NativeInput.Error(operation));
    }

    private void RecordFailure(Exception exception, string cause = "原生輸入操作失敗")
    {
        _hookFailed = true;
        bool first = Interlocked.CompareExchange(ref _failure, exception, null) is null;
        if (first)
            Volatile.Write(ref _failureCause, cause);
        ReturnLocal(InputStopReason.HookFailure);
        if (first)
            _ = Task.Run(() => Console.Error.WriteLine($"錯誤：輸入橋接已停用（{cause}；HRESULT 0x{exception.HResult:X8}）。Windows 輸入已放行，請重新啟動 KeyHop。"));
    }

    private async Task MonitorAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            while (await timer.WaitForNextTickAsync(_lifetime.Token))
            {
                if (_stopping)
                    return;
                if (Environment.TickCount64 - Interlocked.Read(ref _heartbeat) > 500)
                {
                    RecordFailure(new TimeoutException("Input message loop stalled."), "輸入訊息迴圈超過 500 ms 未回應");
                    return;
                }
                if (!NativeInput.IsDefaultInputDesktop())
                    ReturnLocal(InputStopReason.DesktopChanged);
                if (IsRemote && Volatile.Read(ref _target) is { } target && !target.IsReady)
                    _peripheral?.Forget();
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) { RecordFailure(exception); }
    }

    private void StartEntry(int requestedGeneration)
    {
        if (!IsAvailable || Volatile.Read(ref _localOperations) != 0 || _peripheral is null || !_entry.IsCompleted || _pendingTarget is not null ||
            requestedGeneration != Volatile.Read(ref _generation))
            return;
        if (!_observing.IsCompleted)
        {
            _ = Task.Run(() => Console.Error.WriteLine("請稍候：上一批遠端輸入與放開報告仍在結束中，輸入留在 Windows。"));
            return;
        }
        lock (_switchGate)
        {
            if (!IsAvailable || _localOperations != 0 || requestedGeneration != Volatile.Read(ref _generation))
                return;
            int generation = Interlocked.Increment(ref _generation);
            _entry = Task.Run(() => PrepareEntryAsync(generation));
        }
    }

    private async Task PrepareEntryAsync(int generation)
    {
        GattHidPeripheral.InputTarget? target = null;
        try
        {
            if (_peripheral is null)
                return;
            target = await _peripheral.OpenInputTargetAsync(_lifetime.Token);
            if (!await target.ReleaseAsync(_lifetime.Token) || !target.IsReady)
                throw new ProbeFailure("接管前的放開報告或通道檢查失敗，輸入留在 Windows。");
            if (_stopping || generation != Volatile.Read(ref _generation))
                return;
            _pendingGeneration = generation;
            Volatile.Write(ref _pendingTarget, target);
            target = null;
            if (!Post(EntryReady))
                Interlocked.Exchange(ref _pendingTarget, null)?.Dispose();
        }
        catch (ProbeFailure exception)
        {
            Console.Error.WriteLine($"無法切換：{exception.Message}");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"無法切換：接收端檢查失敗（HRESULT 0x{exception.HResult:X8}）。輸入留在 Windows。");
        }
        finally
        {
            target?.Dispose();
        }
    }

    private void CompleteEntry()
    {
        var target = Interlocked.Exchange(ref _pendingTarget, null);
        if (target is null)
            return;
        try
        {
            if (!IsAvailable || _localOperations != 0 || _pendingGeneration != Volatile.Read(ref _generation))
                return;
            if (!_capture.PrepareEntry() || !PhysicalKeysReleased())
            {
                _ = Task.Run(() => Console.Error.WriteLine($"未切換：請放開全部按鍵與滑鼠按鈕，再按 {Shortcuts.ToggleText}。"));
                return;
            }
            if (!NativeInput.IsDefaultInputDesktop())
            {
                _ = Task.Run(() => Console.Error.WriteLine("未切換：本階段僅支援一般互動桌面。"));
                return;
            }
            // A cursor still parked from an earlier entry is not the user's position; keep the saved one.
            if (!_cursorParked)
            {
                if (_pendingEntryCursor is { } triggerCursor)
                    _savedCursor = triggerCursor;
                else if (NativeInput.GetPhysicalCursorPos(out _savedCursor) == 0)
                    throw NativeInput.Error("讀取本機游標");
            }
            _pendingEntryCursor = null;
            Volatile.Write(ref _snapToEntryEdge, 0);
            int width = NativeInput.GetSystemMetrics(0);
            int height = NativeInput.GetSystemMetrics(1);
            _anchor = new() { X = width / 2, Y = height / 2 };
            _movingCursor = true;
            try
            {
                if (NativeInput.SetPhysicalCursorPos(_anchor.X, _anchor.Y) == 0)
                    throw NativeInput.Error("停放本機游標");
                _cursorParked = true;
            }
            finally { _movingCursor = false; }
            ShowSurface();
            InputEdge entryEdge = _pendingEntryEdge ?? SelectedEdge;
            _pendingEntryEdge = null;
            _activeEntryEdge = entryEdge;
            lock (_switchGate)
            {
                if (!IsAvailable || _localOperations != 0 || _pendingGeneration != Volatile.Read(ref _generation))
                {
                    Post(RestoreLocal);
                    return;
                }
                _edgeSwitch.EnterRemote(entryEdge, width, height, _savedCursor.X, _savedCursor.Y);
                var activeTarget = target;
                Volatile.Write(ref _target, activeTarget);
                Interlocked.Exchange(ref _ignoredHorizontalWheel, 0);
                var relay = new InputRelay(activeTarget, ReceiverState.Ready, _ => Post(RestoreLocal));
                IReadOnlyList<(int X, int Y)> path = [];
                if (EntryPlacementMode == EntryPlacement.Direct)
                {
                    int virtualTop = NativeInput.GetSystemMetrics(77);
                    int virtualHeight = NativeInput.GetSystemMetrics(79);
                    int offset = virtualHeight > 0
                        ? EdgeSwitchTracker.EntryVerticalOffset(_savedCursor.Y, virtualTop, virtualHeight, ReceiverHeight)
                        : ReceiverHeight / 2;
                    int? currentOffset = _edgeSwitch.LastRemoteVerticalFraction is { } fraction
                        ? (int)Math.Round(fraction * ReceiverHeight)
                        : null;
                    path = EdgeSwitchTracker.EntryPath(entryEdge, offset, currentOffset, ReceiverHeight);
                }
                foreach (var (positionX, positionY) in path)
                {
                    if (!relay.TryPositionAtEdge(positionX, positionY))
                        break;
                }
                Volatile.Write(ref _relay, relay);
                StateChanged?.Invoke();
                _observing = Task.Run(() => ObserveRelayAsync(relay, activeTarget));
                target = null;
            }
        }
        finally
        {
            target?.Dispose();
        }
    }

    private async Task ObserveRelayAsync(InputRelay relay, GattHidPeripheral.InputTarget target)
    {
        try
        {
            if (relay.IsActive)
                Console.WriteLine($"實體輸入目的地：{target.Name}。{Shortcuts.ReturnText} 可立即返回 Windows。");
            InputStopReason stopped = await relay.Stopped;
            string reason = stopped switch
            {
                InputStopReason.Returned or InputStopReason.ForceReturn => "手動返回",
                InputStopReason.ReceiverUnavailable => "接收端失去就緒狀態",
                InputStopReason.TransportTimeout => "傳送逾時",
                InputStopReason.Backpressure => "輸入積壓",
                InputStopReason.UnsupportedInput => "遇到未支援的輸入",
                InputStopReason.DesktopChanged => "桌面或工作階段改變",
                InputStopReason.HookFailure => $"輸入 Hook 失效：{Volatile.Read(ref _failureCause) ?? "未確認原因"}",
                InputStopReason.Stopped => "橋接停止",
                _ => "報告傳送失敗"
            };
            Console.WriteLine($"實體輸入目的地：Windows（{reason}）。不會自動切回接收端。");
            StateChanged?.Invoke();
            if (stopped is not (InputStopReason.Returned or InputStopReason.ForceReturn or InputStopReason.Stopped))
                UpdateStatus(null, new($"已回到 Windows：{reason}。不會自動切回 iPad。", true));
            await relay.Completion;
            var metrics = relay.Metrics;
            double burstPercent = metrics.MovementIntervals == 0 ? 0 : 100.0 * metrics.BurstMovementIntervals / metrics.MovementIntervals;
            Console.WriteLine(
                $"輸入效能統計（不含按鍵內容／座標）：滑鼠事件 {metrics.MouseEvents}、已合併 {metrics.CoalescedMouseEvents}、已送出報告 {metrics.ReportsSent}、" +
                $"滾輪事件 {metrics.WheelEvents}、略過水平捲動 {Interlocked.Read(ref _ignoredHorizontalWheel)}；" +
                $"排隊平均／p95上限／最大 {metrics.AverageQueueMilliseconds:F1}/{metrics.P95QueueMilliseconds:F1}/{metrics.MaximumQueueMilliseconds:F1} ms；" +
                $"傳送呼叫平均／p95上限／最大 {metrics.AverageSendMilliseconds:F1}/{metrics.P95SendMilliseconds:F1}/{metrics.MaximumSendMilliseconds:F1} ms；" +
                $"移動事件間隔 p50上限／p95上限／最大 {metrics.P50MovementIntervalMilliseconds:F1}/{metrics.P95MovementIntervalMilliseconds:F1}/{metrics.MaximumMovementIntervalMilliseconds:F1} ms" +
                $"（{metrics.MovementIntervals} 筆，≤1 ms 占 {burstPercent:F0}%）。");
            Console.WriteLine(target.ConnectionDiagnostics());
            if (!relay.Released)
                Console.Error.WriteLine("警告：遠端放開報告未確認送達。請檢查 iPad 是否有卡鍵或按鈕仍按住。");
            if (relay.Failure is { } failure)
                Console.Error.WriteLine($"輸入傳送診斷：HRESULT 0x{failure.HResult:X8}；未記錄輸入內容。");
        }
        finally
        {
            Interlocked.CompareExchange(ref _target, null, target);
            target.Dispose();
        }
    }

    internal static bool PhysicalKeysReleased()
    {
        for (int key = 1; key < 256; key++)
        {
            if ((NativeInput.GetAsyncKeyState(key) & 0x8000) != 0)
                return false;
        }
        return true;
    }

    private void RestoreCursor()
    {
        if (!_cursorParked || IsRemote || !NativeInput.IsDefaultInputDesktop())
            return;
        _movingCursor = true;
        try
        {
            var restore = _savedCursor;
            if (Volatile.Read(ref _snapToEntryEdge) != 0)
            {
                // Leaving the receiver through its edge re-enters Windows at the edge it was left from.
                int left = NativeInput.GetSystemMetrics(76);
                int top = NativeInput.GetSystemMetrics(77);
                int width = NativeInput.GetSystemMetrics(78);
                int height = NativeInput.GetSystemMetrics(79);
                if (width > 0 && height > 0)
                {
                    restore.X = _activeEntryEdge == InputEdge.Left ? left : left + width - 1;
                    restore.Y = Math.Clamp(restore.Y, top, top + height - 1);
                }
            }
            if (NativeInput.SetPhysicalCursorPos(restore.X, restore.Y) == 0)
                throw NativeInput.Error("還原本機游標");
            _cursorParked = false;
            Volatile.Write(ref _snapToEntryEdge, 0);
        }
        finally { _movingCursor = false; }
    }

    private void ShowSurface()
    {
        // Two-finger touchpad gestures over DirectManipulation apps bypass WH_MOUSE_LL; over this
        // surface Windows falls back to wheel messages that the hook can forward and suppress.
        _surfaceShown = true;
        if (NativeInput.SetWindowPos(_surface, -1, _anchor.X - SurfaceRadius, _anchor.Y - SurfaceRadius,
                2 * SurfaceRadius, 2 * SurfaceRadius, 0x0010 | 0x0040) == 0)
            throw NativeInput.Error("顯示捲動捕捉層");
        // Cursor shape is only refreshed on mouse movement, which is suppressed while remote, so hide it now
        // and re-issue the park position to make Windows ask the surface for its cursor.
        NativeInput.SetCursor(0);
        _movingCursor = true;
        try { _ = NativeInput.SetPhysicalCursorPos(_anchor.X, _anchor.Y); }
        finally { _movingCursor = false; }
    }

    private void HideSurface()
    {
        // A visible surface would swallow local clicks at the screen center after returning.
        if (!_surfaceShown || IsRemote)
            return;
        // Cleared first so a failure is reported once instead of retried by every RestoreLocal.
        _surfaceShown = false;
        if (NativeInput.SetWindowPos(_surface, 0, 0, 0, 0, 0, 0x0080 | 0x0010 | 0x0004 | 0x0002 | 0x0001) == 0)
            throw NativeInput.Error("隱藏捲動捕捉層");
    }

    private void RestoreLocalPresentation()
    {
        try { HideSurface(); }
        finally { RestoreCursor(); }
    }

    private void TrayAction(Action action)
    {
        try { action(); }
        catch (Exception exception)
        {
            _ = Task.Run(() => Console.Error.WriteLine($"警告：系統匣操作失敗（HRESULT 0x{exception.HResult:X8}）。輸入橋接不受影響。"));
        }
    }

    private void ApplyPendingShortcuts()
    {
        var pending = Interlocked.Exchange(ref _pendingShortcuts, null);
        if (pending is null)
            return;
        var previous = _capture.Shortcuts;
        UnregisterHotkeys();
        if (TryRegisterHotkeys(pending.Settings))
        {
            _capture.SetShortcuts(pending.Settings);
            pending.Completion.TrySetResult();
            return;
        }
        // The old pair is restored so a taken key never leaves the bridge without a way back.
        UnregisterHotkeys();
        bool restored = TryRegisterHotkeys(previous);
        pending.Completion.TrySetException(new ProbeFailure(restored
            ? $"無法註冊 {pending.Settings.ToggleText} 或 {pending.Settings.ReturnText}，可能已被其他程式占用；仍使用 {previous.ToggleText}、{previous.ReturnText}。"
            : "無法註冊新的快捷鍵，也無法還原原本的快捷鍵。請結束後重新啟動 KeyHop；仍可用系統匣或視窗返回 Windows。"));
    }

    private bool TryRegisterHotkeys(ShortcutSettings shortcuts)
    {
        if (NativeInput.RegisterHotKey(_window, 1, 0x4003, (uint)shortcuts.ToggleVirtualKey) == 0)
            return false;
        _toggleHotkey = true;
        if (NativeInput.RegisterHotKey(_window, 2, 0x4003, (uint)shortcuts.ReturnVirtualKey) == 0)
            return false;
        _returnHotkey = true;
        return true;
    }

    private void UnregisterHotkeys()
    {
        if (_returnHotkey && NativeInput.UnregisterHotKey(_window, 2) != 0)
            _returnHotkey = false;
        if (_toggleHotkey && NativeInput.UnregisterHotKey(_window, 1) != 0)
            _toggleHotkey = false;
    }

    private nint HandleWindow(nint window, uint message, nuint wParam, nint lParam)
    {
        Interlocked.Exchange(ref _heartbeat, Environment.TickCount64);
        if (message == _taskbarCreated && message != 0)
        {
            TrayAction(() => _tray?.Restore());
            return 0;
        }
        switch (message)
        {
            case TrayUpdate:
                ConnectionSummary summary;
                StatusNotice? notice;
                lock (_trayGate)
                {
                    summary = _traySummary;
                    notice = _trayNotice;
                    _trayNotice = null;
                }
                TrayAction(() => _tray?.Update(summary, notice));
                return 0;
            case ApplyShortcuts:
                ApplyPendingShortcuts();
                return 0;
            case TrayIcon.Callback when lParam == 0x202 && !IsRemote:
                OpenRequested?.Invoke();
                return 0;
            case TrayIcon.Callback when lParam == 0x205 && !IsRemote:
                int command = 0;
                TrayAction(() => command = _tray?.ShowMenu() ?? 0);
                if (command == TrayIcon.OpenCommand)
                    OpenRequested?.Invoke();
                else if (command == TrayIcon.AuthorizeCommand)
                    AuthorizeRequested?.Invoke();
                else if (command == TrayIcon.QuitCommand)
                    QuitRequested?.Invoke();
                return 0;
            case BeginEntry: StartEntry(unchecked((int)wParam)); return 0;
            case EntryReady: CompleteEntry(); return 0;
            case RestoreLocal:
                _capture.CancelEntry();
                _edgeSwitch.Reset();
                _pendingEntryEdge = null;
                _pendingEntryCursor = null;
                RestoreLocalPresentation();
                return 0;
            case 0x00FF:
                HandleRawInput(lParam);
                return NativeInput.DefWindowProc(window, message, wParam, lParam);
            case 0x0113:
                if (!IsRemote)
                    RestoreLocalPresentation();
                return 0;
            case 0x0021:
                return 3;
            case 0x0020 when window == _surface:
                // The remote cursor is on the receiver; the parked local one must not show, e.g. as a busy cursor.
                NativeInput.SetCursor(0);
                return 1;
            case 0x0312:
                // A registered hotkey arriving here bypassed our keyboard hook; do not capture again.
                RecordFailure(new InvalidOperationException("Keyboard hook did not handle the shortcut."), "切換快捷鍵未經鍵盤 Hook");
                return 0;
            case 0x02B1 when wParam is 2 or 4 or 6 or 7:
            case 0x0218 when wParam == 4:
            case 0x0011:
            case 0x0016:
                ReturnLocal(InputStopReason.DesktopChanged);
                return 1;
            case Close:
                _stopping = true;
                ReturnLocal(InputStopReason.Stopped);
                NativeInput.PostQuitMessage(0);
                return 0;
        }
        return NativeInput.DefWindowProc(window, message, wParam, lParam);
    }

    private bool HandleKeyboard(NativeInput.KeyboardData data, uint message)
    {
        Interlocked.Exchange(ref _heartbeat, Environment.TickCount64);
        if ((data.Flags & 0x10) != 0 || message is not (0x0100 or 0x0101 or 0x0104 or 0x0105))
            return false;
        var relay = Volatile.Read(ref _relay);
        var route = _capture.Key((int)data.VirtualKey, (int)data.ScanCode, (data.Flags & 1) != 0,
            message is 0x0100 or 0x0104, relay?.IsActive == true);
        if (route.Action != InputControlAction.None)
            ReturnLocal(route.Action switch
            {
                InputControlAction.Return => InputStopReason.Returned,
                InputControlAction.ForceReturn => InputStopReason.ForceReturn,
                InputControlAction.SecureAttention => InputStopReason.DesktopChanged,
                _ => InputStopReason.UnsupportedInput
            });
        if (route.Report is { } report)
            relay?.TryKeyboard(report);
        if (Volatile.Read(ref _localOperations) != 0)
            _capture.CancelEntry();
        if (_capture.TakeEntryRequest())
        {
            _pendingEntryEdge = SelectedEdge;
            _pendingEntryCursor = null;
            Post(BeginEntry, unchecked((nuint)(uint)Volatile.Read(ref _generation)));
        }
        return route.Suppress;
    }

    private unsafe void HandleRawInput(nint rawInputHandle)
    {
        if (_verifyOnly || _stopping || !IsAvailable || _peripheral is null)
            return;
        if (IsRemote || Volatile.Read(ref _localOperations) != 0 || !_capture.AllReleased)
        {
            Interlocked.Increment(ref _gatedRawEvents);
            _edgeSwitch.ResetLocalPush();
            return;
        }

        NativeInput.RawInput rawInput = default;
        uint size = (uint)sizeof(NativeInput.RawInput);
        uint bytesRead = NativeInput.GetRawInputData(rawInputHandle, 0x10000003, &rawInput,
            ref size, (uint)sizeof(NativeInput.RawInputHeader));
        if (bytesRead == uint.MaxValue)
            throw NativeInput.Error("讀取滑鼠原始輸入");
        if (bytesRead < sizeof(NativeInput.RawInputHeader))
            throw new ProbeFailure("滑鼠原始輸入大小或類型不符。");
        if (rawInput.Header.Type != 0)
            return;
        if (bytesRead < sizeof(NativeInput.RawInput) || rawInput.Header.Size < sizeof(NativeInput.RawInput))
            throw new ProbeFailure("滑鼠原始輸入大小或類型不符。");
        if ((rawInput.Mouse.Flags & 1) != 0)
            return;
        if (NativeInput.GetPhysicalCursorPos(out var cursor) == 0)
            throw NativeInput.Error("讀取邊緣切換游標");
        int virtualLeft = NativeInput.GetSystemMetrics(76);
        int virtualWidth = NativeInput.GetSystemMetrics(78);
        if (virtualWidth <= 0)
            throw NativeInput.Error("讀取虛擬桌面範圍");
        InputEdge? triggered;
        if (AutoEdge)
        {
            triggered = _edgeSwitch.ObserveLocalAuto(rawInput.Mouse.LastX, rawInput.Mouse.LastY,
                cursor.X, cursor.Y, virtualLeft, virtualLeft + virtualWidth);
        }
        else
        {
            InputEdge fixedEdge = SelectedEdge;
            triggered = _edgeSwitch.ObserveLocal(rawInput.Mouse.LastX, rawInput.Mouse.LastY,
                cursor.X, cursor.Y, virtualLeft, virtualLeft + virtualWidth, fixedEdge) ? fixedEdge : null;
        }
        if (triggered is not { } edge)
            return;
        if (!_capture.RequestEntry(remote: false) || !_capture.TakeEntryRequest())
            return;
        if (AutoEdge)
            Interlocked.Exchange(ref _selectedEdge, (int)edge);
        _pendingEntryEdge = edge;
        _pendingEntryCursor = cursor;
        Post(BeginEntry, unchecked((nuint)(uint)Volatile.Read(ref _generation)));
    }

    private bool HandleMouse(NativeInput.MouseData data, uint message)
    {
        Interlocked.Exchange(ref _heartbeat, Environment.TickCount64);
        if (_movingCursor || (data.Flags & 1) != 0)
            return false;
        var relay = Volatile.Read(ref _relay);
        bool remote = relay?.IsActive == true;
        (byte button, bool down) = message switch
        {
            0x0201 => ((byte)1, true),
            0x0202 => ((byte)1, false),
            0x0204 => ((byte)2, true),
            0x0205 => ((byte)2, false),
            0x0207 => ((byte)4, true),
            0x0208 => ((byte)4, false),
            0x020B => (ExtraButton(data.Data), true),
            0x020C => (ExtraButton(data.Data), false),
            _ => ((byte)0, false)
        };
        if (button != 0)
        {
            var route = _capture.Button(button, down, remote);
            if (route.SendReport)
                relay?.TryMouse(0, 0, 0, route.Buttons);
            if (Volatile.Read(ref _localOperations) != 0)
                _capture.CancelEntry();
            if (_capture.TakeEntryRequest())
            {
                _pendingEntryCursor = null;
                Post(BeginEntry, unchecked((nuint)(uint)Volatile.Read(ref _generation)));
            }
            return route.Suppress;
        }
        if (!remote || relay is null)
            return false;
        switch (message)
        {
            case 0x0200:
                // The event position and a later cursor query are not an atomic snapshot.
                int x = data.Position.X - _anchor.X;
                int y = data.Position.Y - _anchor.Y;
                if (_edgeSwitch.ObserveRemote(x, y))
                {
                    Volatile.Write(ref _snapToEntryEdge, 1);
                    ReturnLocal(InputStopReason.Returned);
                    return true;
                }
                if (x != 0 || y != 0)
                    relay.TryMouse(x, y, 0, _capture.RemoteButtons);
                return true;
            case 0x020A:
                int steps = _capture.WheelSteps(unchecked((short)(data.Data >> 16)));
                if (steps != 0)
                    relay.TryMouse(0, 0, steps, _capture.RemoteButtons);
                return true;
            case 0x020E:
                // The HID mouse report has no horizontal pan; suppress it so Windows does not scroll locally.
                Interlocked.Increment(ref _ignoredHorizontalWheel);
                return true;
            default:
                ReturnLocal(InputStopReason.UnsupportedInput);
                return false;
        }
    }

    private static byte ExtraButton(uint data) => (data >> 16) switch
    {
        1 => 8,
        2 => 16,
        _ => 0
    };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam)
    {
        var bridge = Volatile.Read(ref _current);
        try { return bridge?.HandleWindow(window, message, wParam, lParam) ?? NativeInput.DefWindowProc(window, message, wParam, lParam); }
        catch (Exception exception)
        {
            bridge?.RecordFailure(exception);
            return NativeInput.DefWindowProc(window, message, wParam, lParam);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe nint KeyboardHook(int code, nuint wParam, nint lParam)
    {
        var bridge = Volatile.Read(ref _current);
        try
        {
            if (code == 0 && bridge is { IsAvailable: true } && bridge.HandleKeyboard(*(NativeInput.KeyboardData*)lParam, (uint)wParam))
                return 1;
        }
        catch (Exception exception) { bridge?.RecordFailure(exception); }
        return NativeInput.CallNextHookEx(0, code, wParam, lParam);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe nint MouseHook(int code, nuint wParam, nint lParam)
    {
        var bridge = Volatile.Read(ref _current);
        try
        {
            if (code == 0 && bridge is { IsAvailable: true } && bridge.HandleMouse(*(NativeInput.MouseData*)lParam, (uint)wParam))
                return 1;
        }
        catch (Exception exception) { bridge?.RecordFailure(exception); }
        return NativeInput.CallNextHookEx(0, code, wParam, lParam);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Stop();
        if (_peripheral is not null)
            _peripheral.InputUnavailable -= ReceiverUnavailable;
        _cancellation.Dispose();
        await _lifetime.CancelAsync();
        if (!_threadStarted)
            _finished.TrySetResult();
        try
        {
            await Task.WhenAll(_finished.Task, _monitor, _entry, _observing).WaitAsync(TimeSpan.FromSeconds(4));
        }
        catch (TimeoutException)
        {
            throw new ProbeFailure("Windows 輸入已放行，但輸入橋接未在期限內完整關閉。請結束此程序並檢查 iPad 的按鍵狀態。");
        }
        finally
        {
            Interlocked.Exchange(ref _pendingTarget, null)?.Dispose();
        }
        _lifetime.Dispose();
        if (_failure is not null)
            throw new ProbeFailure($"輸入橋接發生錯誤（HRESULT 0x{_failure.HResult:X8}）；輸入留在 Windows。");
    }

    private sealed class LocalOperation(WindowsInputBridge owner) : IDisposable
    {
        private WindowsInputBridge? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.FinishLocalOperation();
    }

    private sealed class VerificationTransport : IInputTransport
    {
        public TaskCompletionSource<InputReport> Sent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task SendAsync(InputReport report, CancellationToken cancellationToken)
        {
            Sent.TrySetResult(report);
            return Task.CompletedTask;
        }
        public Task<bool> ReleaseAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
