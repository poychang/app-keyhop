using System.Collections.Concurrent;
using KeyHop.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace KeyHop.Platform;

internal sealed class GattHidPeripheral : IAsyncDisposable
{
    private const byte AttValueNotAllowed = 0x13;
    private readonly GattServiceProvider _provider;
    private readonly GattServiceProvider _batteryProvider;
    private readonly GattLocalCharacteristic _keyboard;
    private readonly GattLocalCharacteristic _mouse;
    private readonly GattLocalCharacteristic _leds;
    private readonly GattLocalCharacteristic _control;
    private readonly ConcurrentDictionary<string, bool> _suspended = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _ledValues = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _batteryStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _advertisingLock = new();
    private readonly SemaphoreSlim _authorizeGate = new(1, 1);
    private readonly AdvertisementLifecycle _hidAdvertising = new();
    private readonly AdvertisementLifecycle _batteryAdvertising = new();
    private List<ReceiverCandidate> _listed = [];
    private string? _authorizedId;
    private GattSession? _authorizedSession;
    private byte[] _keyboardValue = HidReports.Keyboard();
    private byte[] _mouseValue = HidReports.Mouse();
    private volatile bool _faulted;
    private volatile bool _stopping;
    private bool _advertisingRequested;

    private GattHidPeripheral(GattServiceProvider provider, GattServiceProvider batteryProvider, GattLocalCharacteristic keyboard,
        GattLocalCharacteristic mouse, GattLocalCharacteristic leds, GattLocalCharacteristic control)
    {
        _provider = provider;
        _batteryProvider = batteryProvider;
        _keyboard = keyboard;
        _mouse = mouse;
        _leds = leds;
        _control = control;
        _keyboard.ReadRequested += ReadRequested;
        _mouse.ReadRequested += ReadRequested;
        _leds.ReadRequested += ReadRequested;
        _leds.WriteRequested += WriteRequested;
        _control.WriteRequested += WriteRequested;
        _keyboard.SubscribedClientsChanged += SubscriptionsChanged;
        _mouse.SubscribedClientsChanged += SubscriptionsChanged;
        _provider.AdvertisementStatusChanged += AdvertisementChanged;
        _batteryProvider.AdvertisementStatusChanged += AdvertisementChanged;
    }

    public static async Task<GattHidPeripheral> CreateAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var result = await GattServiceProvider.CreateAsync(Uuid(0x1812)).AsTask(timeout.Token);
        if (result.Error != BluetoothError.Success || result.ServiceProvider is null)
            throw new ProbeFailure($"HID 服務建立失敗（{result.Error}）。系統原則或平台限制可能使此電腦無法使用 KeyHop。");

        var service = result.ServiceProvider.Service;
        await CreateCharacteristicAsync(service, 0x2A4A, GattCharacteristicProperties.Read,
            [0x11, 0x01, 0x00, 0x02], GattProtectionLevel.Plain, timeout.Token);
        await CreateCharacteristicAsync(service, 0x2A4B, GattCharacteristicProperties.Read,
            HidReports.ReportMap.ToArray(), GattProtectionLevel.Plain, timeout.Token);
        var keyboard = await CreateCharacteristicAsync(service, 0x2A4D,
            GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify,
            null, GattProtectionLevel.EncryptionRequired, timeout.Token);
        var mouse = await CreateCharacteristicAsync(service, 0x2A4D,
            GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify,
            null, GattProtectionLevel.EncryptionRequired, timeout.Token);
        var leds = await CreateCharacteristicAsync(service, 0x2A4D,
            GattCharacteristicProperties.Read | GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse,
            null, GattProtectionLevel.EncryptionRequired, timeout.Token);
        var control = await CreateCharacteristicAsync(service, 0x2A4C,
            GattCharacteristicProperties.WriteWithoutResponse,
            null, GattProtectionLevel.EncryptionRequired, timeout.Token);
        await AddReportReferenceAsync(keyboard, HidReports.KeyboardReportId, 1, timeout.Token);
        await AddReportReferenceAsync(mouse, HidReports.MouseReportId, 1, timeout.Token);
        await AddReportReferenceAsync(leds, HidReports.KeyboardReportId, 2, timeout.Token);
        var battery = await GattServiceProvider.CreateAsync(Uuid(0x180F)).AsTask(timeout.Token);
        if (battery.Error != BluetoothError.Success || battery.ServiceProvider is null)
            throw new ProbeFailure($"電量服務建立失敗（{battery.Error}）。");
        // Fixed synthetic battery level for the probe, not the PC's measured charge.
        await CreateCharacteristicAsync(battery.ServiceProvider.Service, 0x2A19,
            GattCharacteristicProperties.Read, [100], GattProtectionLevel.Plain, timeout.Token);
        return new(result.ServiceProvider, battery.ServiceProvider, keyboard, mouse, leds, control);
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _advertisingRequested = true;
        // Only HID requests connectable advertising; publish Battery for service discovery.
        _batteryProvider.StartAdvertising(new GattServiceProviderAdvertisingParameters
        {
            IsConnectable = false,
            IsDiscoverable = true
        });
        _provider.StartAdvertising(new GattServiceProviderAdvertisingParameters
        {
            IsConnectable = true,
            IsDiscoverable = true
        });
        try
        {
            if (!await AdvertisementStartup.WaitAsync(
                _started.Task, _batteryStarted.Task, () => IsAdvertising, cancellationToken))
                throw new ProbeFailure("廣播在啟動過程中失效。請勿繼續配對。");
        }
        catch (TimeoutException)
        {
            lock (_advertisingLock)
            {
                _faulted = true;
                throw new ProbeFailure($"鍵鼠（HID）廣播未在 10 秒內啟動（事件狀態：{_hidAdvertising.LastStatus}；系統狀態：{_provider.AdvertisementStatus}；電量 Battery 發佈：{_batteryProvider.AdvertisementStatus}）。請先關閉其他 BLE 周邊程式並檢查藍牙診斷；目前尚未確定原因。");
            }
        }
        Console.WriteLine(IsBatteryPublished
            ? "電量服務（Battery）：已發佈（Started），iPad 連線後可查詢。"
            : $"警告：電量服務（Battery）尚未確認發佈（系統狀態：{_batteryProvider.AdvertisementStatus}）。鍵鼠驗證可繼續，但請在驗收紀錄註記此狀態。");
    }

    public bool IsBatteryPublished
    {
        get
        {
            lock (_advertisingLock)
            {
                return !_stopping &&
                    _batteryAdvertising.Progress == AdvertisementProgress.Started &&
                    _batteryProvider.AdvertisementStatus == GattServiceProviderAdvertisementStatus.Started;
            }
        }
    }

    internal static async Task<List<ReceiverCandidate>> GetPairedReceiversAsync(CancellationToken cancellationToken)
    {
        const string connectionProperty = "System.Devices.Aep.IsConnected";
        using var enumerationTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        enumerationTimeout.CancelAfter(TimeSpan.FromSeconds(5));
        var paired = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
            new List<string> { connectionProperty }, DeviceInformationKind.AssociationEndpoint).AsTask(enumerationTimeout.Token);
        List<ReceiverCandidate> candidates = [];
        foreach (var device in paired)
        {
            bool? connected = device.Properties.TryGetValue(connectionProperty, out var value) && value is bool flag ? flag : null;
            candidates.Add(new(device.Id, DisplayName(device.Name), device.Pairing.IsPaired, connected, false, false));
        }
        return candidates;
    }

    internal static async Task<string?> DescribeLinkAsync(string id, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return "連線參數：此 Windows 版本不提供讀取 API";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var device = await BluetoothLEDevice.FromIdAsync(id).AsTask(timeout.Token);
            if (device is null || device.ConnectionStatus != BluetoothConnectionStatus.Connected)
                return null;
            return $"連線參數（僅讀取）：{LinkParameters(device)}";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return "連線參數：讀取逾時";
        }
        catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
        {
            return $"連線參數：讀取失敗（HRESULT 0x{exception.HResult:X8}）";
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.22000.0")]
    private static string LinkParameters(BluetoothLEDevice device)
    {
        var parameters = device.GetConnectionParameters();
        var phy = device.GetConnectionPhy();
        return $"間隔 {parameters.ConnectionInterval * 1.25:F2} ms、" +
            $"延遲 {parameters.ConnectionLatency} 個連線事件、監督逾時 {parameters.LinkTimeout * 10} ms；" +
            $"PHY 傳送 {PhyName(phy.TransmitInfo)}／接收 {PhyName(phy.ReceiveInfo)}";
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.22000.0")]
    private static string PhyName(BluetoothLEConnectionPhyInfo info) =>
        info.IsUncoded2MPhy ? "2M" : info.IsUncoded1MPhy ? "1M" : info.IsCodedPhy ? "Coded" : "未知";

    private async Task<List<ReceiverCandidate>> GetReceiversAsync(CancellationToken cancellationToken)
    {
        var paired = await GetPairedReceiversAsync(cancellationToken);
        var candidates = paired.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var ids = _keyboard.SubscribedClients.Select(client => client.Session.DeviceId.Id)
            .Concat(_mouse.SubscribedClients.Select(client => client.Session.DeviceId.Id))
            .Distinct(StringComparer.Ordinal).ToArray();
        foreach (string id in ids)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var device = await BluetoothLEDevice.FromIdAsync(id).AsTask(timeout.Token);
            if (device is null)
                throw new ProbeFailure("Windows 無法取得已訂閱接收端的資訊。請重新連線後再重新整理清單。");
            string pairingId = device.DeviceInformation.Id;
            candidates[pairingId] = new(pairingId, DisplayName(device.Name), device.DeviceInformation.Pairing.IsPaired,
                device.ConnectionStatus == BluetoothConnectionStatus.Connected,
                FindClient(_keyboard, id) is not null, FindClient(_mouse, id) is not null)
            { SessionDeviceId = id };
        }
        return candidates.Values.OrderByDescending(c => c.Keyboard && c.Mouse)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
    }

    public async Task ListReceiversAsync(byte[]? remembered, CancellationToken cancellationToken, bool numbered = true)
    {
        if (numbered)
            _listed = [];
        var candidates = await GetReceiversAsync(cancellationToken);
        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            string saved = remembered is not null && RememberedReceiver.Matches(remembered, c.Id) ? " | 已記住" : "";
            bool authorized = c.SessionDeviceId is not null && c.SessionDeviceId == Volatile.Read(ref _authorizedId);
            string prefix = numbered ? $"{i + 1}. " : "";
            Console.WriteLine($"{prefix}{c.Name}{saved} | 已配對：{(c.Paired ? "是" : "否")} | Windows LE：{c.ConnectionDescription} | 鍵盤訂閱：{(c.Keyboard ? "有" : "無")} | 滑鼠訂閱：{(c.Mouse ? "有" : "無")} | 本次授權：{(authorized ? "是" : "否")}");
        }
        if (numbered)
            _listed = candidates;
        if (!candidates.Any(c => c.Keyboard && c.Mouse && c.Paired))
            Console.WriteLine("尚無已配對且鍵鼠皆訂閱的 BLE 接收端。請在 iPad「設定 > 藍牙」連線，再重新整理接收端清單；傳統藍牙或只有系統配對標示不算就緒。");
        else if (numbered)
            Console.WriteLine("核對手上的 iPad 與兩端配對提示，只對預期裝置授權。名稱相同時不要猜選項。");
    }

    // Structured variant for the UI: refreshes the list that AuthorizeAsync(id) selects from.
    public async Task<IReadOnlyList<ReceiverCandidate>> RefreshReceiversAsync(CancellationToken cancellationToken)
    {
        var candidates = await GetReceiversAsync(cancellationToken);
        _listed = candidates;
        return candidates;
    }

    public bool IsAuthorized(ReceiverCandidate candidate) =>
        candidate.SessionDeviceId is not null && candidate.SessionDeviceId == Volatile.Read(ref _authorizedId);

    public Task AuthorizeAsync(string id, byte[]? remembered, CancellationToken cancellationToken)
    {
        int index = _listed.FindIndex(c => c.Id == id);
        if (index < 0)
            throw new ProbeFailure("這個接收端已不在清單中。請重新整理清單後再選擇。");
        return AuthorizeAsync(index + 1, remembered, cancellationToken);
    }

    public async Task AuthorizeAsync(int number, byte[]? remembered, CancellationToken cancellationToken)
    {
        if (number < 1 || number > _listed.Count)
            throw new ProbeFailure("請選擇最近一次清單中的接收端。");
        await AuthorizeCandidateAsync(_listed[number - 1], remembered, cancellationToken);
    }

    // The caller must have asked for this explicitly; a remembered match only finds the candidate.
    public async Task AuthorizeRememberedAsync(byte[] remembered, CancellationToken cancellationToken)
    {
        var matches = RememberedReady(await GetReceiversAsync(cancellationToken), remembered);
        if (matches.Count != 1)
            throw new ProbeFailure("找不到唯一已重新連線的已記住接收端。請在 iPad 確認藍牙連線，或到配對頁面手動核對後授權。");
        await AuthorizeCandidateAsync(matches[0], remembered, cancellationToken);
    }

    public async Task<bool> IsRememberedReceiverReadyAsync(byte[] remembered, CancellationToken cancellationToken) =>
        RememberedReady(await GetReceiversAsync(cancellationToken), remembered).Count == 1;

    private static List<ReceiverCandidate> RememberedReady(IEnumerable<ReceiverCandidate> candidates, byte[] remembered) =>
        candidates.Where(c => c.Paired && c.Keyboard && c.Mouse && RememberedReceiver.Matches(remembered, c.Id)).ToList();

    private async Task AuthorizeCandidateAsync(ReceiverCandidate candidate, byte[]? remembered, CancellationToken cancellationToken)
    {
        if (!_authorizeGate.Wait(0))
            throw new ProbeFailure("另一個授權作業正在進行，請稍候再試。");
        try
        {
            await AuthorizeCoreAsync(candidate, remembered, cancellationToken);
        }
        finally
        {
            _authorizeGate.Release();
        }
    }

    private async Task AuthorizeCoreAsync(ReceiverCandidate candidate, byte[]? remembered, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _authorizedId) is not null)
        {
            bool released = await ReleaseAsync();
            Forget();
            if (!released)
                throw new ProbeFailure("無法向前一個接收端送達放開報告。選擇其他接收端前，請先確認是否有按鍵或滑鼠按鈕卡住。");
        }
        var current = await GetReceiversAsync(cancellationToken);
        if (candidate.SelectionError(current, remembered) is { } reason)
            throw new ProbeFailure(reason);
        string? sessionId = current.First(c => c.Id == candidate.Id).SessionDeviceId;
        if (sessionId is null || await EvaluateReceiverAsync(sessionId, cancellationToken) != ReceiverState.Ready)
            throw new ProbeFailure("授權要求鍵盤與滑鼠報告通道都連至同一個已配對接收端，且兩個通道都已連線、未暫停。");
        var keyboard = FindClient(_keyboard, sessionId)
            ?? throw new ProbeFailure("選取的鍵盤通道已斷線。請重新整理清單。");
        Volatile.Write(ref _authorizedId, sessionId);
        var session = keyboard.Session;
        _authorizedSession = session;
        session.SessionStatusChanged += SessionStatusChanged;
        if (await GetStateAsync(cancellationToken) != ReceiverState.Ready)
        {
            Forget();
            throw new ProbeFailure("授權要求鍵盤與滑鼠報告通道都連至同一個已配對接收端，且兩個通道都已連線、未暫停。");
        }
        Console.WriteLine($"已授權（僅限此次程序）：{candidate.Name}。輸入目的地仍是 Windows；須由邊緣推出或切換快捷鍵才會轉送。");
        StateChanged?.Invoke();
    }

    public async Task RememberAsync(RememberedReceiver store, CancellationToken cancellationToken)
    {
        string? id = Volatile.Read(ref _authorizedId);
        if (id is null)
            throw new ProbeFailure("請先核對接收端身分並授權，再記住。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        using var device = await BluetoothLEDevice.FromIdAsync(id).AsTask(timeout.Token);
        if (device is null || await GetStateAsync(cancellationToken) != ReceiverState.Ready || id != Volatile.Read(ref _authorizedId))
            throw new ProbeFailure("只有已核對、已授權且鍵鼠通道就緒的接收端可以記住。");
        try { store.Save(device.DeviceInformation.Id); }
        catch (InvalidOperationException) { throw new ProbeFailure("已有其他接收端紀錄，請先移除已記住的接收端。"); }
        catch (Exception ex) when (ProbeErrors.IsStorageFailure(ex))
        {
            throw new ProbeFailure($"無法儲存接收端記錄（HRESULT 0x{ex.HResult:X8}）。請檢查個人設定目錄權限與既有記錄；未確認儲存成功。");
        }
        Console.WriteLine("已記住此接收端供下次辨識。下次連線仍須人工授權，不會自動傳送輸入。");
    }

    public bool HasAuthorization => Volatile.Read(ref _authorizedId) is not null;
    public event Action? InputUnavailable;
    // Wakes the status monitor; handlers must be cheap and non-blocking.
    public event Action? StateChanged;

    public async Task<InputTarget> OpenInputTargetAsync(CancellationToken cancellationToken)
    {
        string? id = Volatile.Read(ref _authorizedId);
        var state = id is null ? ReceiverState.AwaitingAuthorization : await GetStateAsync(cancellationToken);
        if (id is null || state != ReceiverState.Ready)
        {
            string reason = state switch
            {
                ReceiverState.Unavailable => "藍牙廣告未運作",
                ReceiverState.AwaitingAuthorization => "尚未授權，或授權已被清除（請重新核對並授權）",
                ReceiverState.AwaitingPairing => "Windows 未與接收端配對",
                ReceiverState.AwaitingChannels => "鍵盤與滑鼠通道未同時連線（iPad 可能已斷線或睡眠）",
                ReceiverState.Suspended => "接收端已暫停",
                _ => "接收端狀態不明"
            };
            throw new ProbeFailure($"接管前須重新核對接收端授權、配對及鍵鼠通道：{reason}。");
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var device = await BluetoothLEDevice.FromIdAsync(id).AsTask(timeout.Token);
        if (device is null)
            throw new ProbeFailure("接管前已無法取得接收端資訊。");
        InputTarget? target = null;
        try
        {
            target = new InputTarget(this, device, id);
            if (!target.IsReady)
                throw new ProbeFailure("接管前接收端狀態已改變，輸入留在 Windows。");
            return target;
        }
        catch
        {
            if (target is not null)
                target.Dispose();
            else
                device.Dispose();
            throw;
        }
    }

    public async Task<ReceiverState> GetStateAsync(CancellationToken cancellationToken)
    {
        string? id = Volatile.Read(ref _authorizedId);
        var state = await EvaluateReceiverAsync(id, cancellationToken);
        return id == Volatile.Read(ref _authorizedId) ? state : ReceiverState.AwaitingAuthorization;
    }

    private async Task<ReceiverState> EvaluateReceiverAsync(string? id, CancellationToken cancellationToken)
    {
        bool paired = false;
        if (id is not null && IsAdvertising)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var device = await BluetoothLEDevice.FromIdAsync(id).AsTask(timeout.Token);
            paired = device?.DeviceInformation.Pairing.IsPaired == true;
        }
        var keyboard = id is null ? null : FindClient(_keyboard, id);
        var mouse = id is null ? null : FindClient(_mouse, id);
        return ReceiverReadiness.Evaluate(new(
            IsAdvertising, id, paired, keyboard is not null && mouse is not null,
            keyboard?.Session.DeviceId.Id, mouse?.Session.DeviceId.Id,
            id is not null && _suspended.GetValueOrDefault(id)));
    }

    public Task SendKeyboardAsync(byte[] report, CancellationToken cancellationToken) =>
        SendAsync(_keyboard, report, cancellationToken);

    public Task SendMouseAsync(byte[] report, CancellationToken cancellationToken) =>
        SendAsync(_mouse, report, cancellationToken);

    private async Task SendAsync(GattLocalCharacteristic characteristic, byte[] report, CancellationToken cancellationToken)
    {
        if (await GetStateAsync(cancellationToken) != ReceiverState.Ready)
            throw new ProbeFailure("接收端已失去就緒狀態。未傳送本次測試輸入；本機輸入仍留在 Windows。");
        string? id = Volatile.Read(ref _authorizedId);
        if (id is null)
            throw new ProbeFailure("傳送通知前，接收端授權已被撤銷。");
        await NotifyTargetAsync(characteristic, report, id, cancellationToken, requireAuthorization: true);
    }

    private async Task NotifyTargetAsync(GattLocalCharacteristic characteristic, byte[] report, string id,
        CancellationToken cancellationToken, bool requireAuthorization, GattSubscribedClient? pinnedClient = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var client = pinnedClient ?? FindClient(characteristic, id);
        if (client is null || client.Session.DeviceId.Id != id || client.Session.SessionStatus != GattSessionStatus.Active ||
            report.Length > client.MaxNotificationSize)
            throw new ProbeFailure("已授權的報告通道無法使用，或其可接受的通知大小不足。");
        if (_suspended.GetValueOrDefault(id) ||
            requireAuthorization && (id != Volatile.Read(ref _authorizedId) || !IsAdvertising))
            throw new ProbeFailure("傳送通知前，接收端的就緒狀態已改變。未傳送新的報告。");
        if (id == Volatile.Read(ref _authorizedId))
        {
            if (characteristic == _keyboard)
                Volatile.Write(ref _keyboardValue, report);
            else
                // Reads must preserve held buttons without replaying relative motion.
                Volatile.Write(ref _mouseValue, HidReports.Mouse(buttons: report[0]));
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        // Never use the overload that notifies all subscribers.
        var result = await characteristic.NotifyValueAsync(Buffer(report), client).AsTask(timeout.Token);
        if (result.Status != GattCommunicationStatus.Success)
            throw new ProbeFailure($"報告通知傳送失敗（{result.Status}）。無法保證輸入或放開報告已送達。");
    }

    public async Task<bool> ReleaseAsync()
    {
        Volatile.Write(ref _keyboardValue, HidReports.Keyboard());
        Volatile.Write(ref _mouseValue, HidReports.Mouse());
        if (Volatile.Read(ref _authorizedId) is null)
        {
            Console.Error.WriteLine("警告：目前沒有已授權的接收端，無法傳送遠端按鍵與滑鼠按鈕的放開報告。");
            return false;
        }
        bool success = true;
        foreach (var (characteristic, report) in new[] { (_keyboard, HidReports.Keyboard()), (_mouse, HidReports.Mouse()) })
        {
            try
            {
                await SendAsync(characteristic, report, CancellationToken.None);
            }
            catch (ProbeFailure exception)
            {
                Console.Error.WriteLine($"警告：放開報告傳送失敗。{exception.Message}");
                success = false;
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("警告：放開報告傳送逾時；請檢查 iPad 是否仍有按鍵或滑鼠按鈕卡住。");
                success = false;
            }
            catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
            {
                ProbeErrors.WritePlatformFailure("傳送放開報告", exception);
                success = false;
            }
        }
        if (!success)
            Forget();
        return success;
    }

    public void Forget()
    {
        InputUnavailable?.Invoke();
        Interlocked.Exchange(ref _authorizedId, null);
        var session = Interlocked.Exchange(ref _authorizedSession, null);
        if (session is not null)
            session.SessionStatusChanged -= SessionStatusChanged;
        Volatile.Write(ref _keyboardValue, HidReports.Keyboard());
        Volatile.Write(ref _mouseValue, HidReports.Mouse());
        Console.WriteLine("已清除授權。輸入目的地：Windows。Windows 藍牙配對保持不變。");
        StateChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        if (_stopping)
            return;
        InputUnavailable?.Invoke();
        bool released = true;
        bool stopped = true;
        try
        {
            if (Volatile.Read(ref _authorizedId) is not null)
                released = await ReleaseAsync();
        }
        finally
        {
            _stopping = true;
            try
            {
                Forget();
            }
            finally
            {
                if (_advertisingRequested)
                {
                    foreach (var provider in new[] { _provider, _batteryProvider })
                    {
                        try
                        {
                            provider.StopAdvertising();
                        }
                        catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
                        {
                            ProbeErrors.WritePlatformFailure("停止廣播", exception);
                            stopped = false;
                        }
                    }
                }
            }
            _provider.AdvertisementStatusChanged -= AdvertisementChanged;
            _batteryProvider.AdvertisementStatusChanged -= AdvertisementChanged;
            _keyboard.SubscribedClientsChanged -= SubscriptionsChanged;
            _mouse.SubscribedClientsChanged -= SubscriptionsChanged;
            _keyboard.ReadRequested -= ReadRequested;
            _mouse.ReadRequested -= ReadRequested;
            _leds.ReadRequested -= ReadRequested;
            _leds.WriteRequested -= WriteRequested;
            _control.WriteRequested -= WriteRequested;
            _suspended.Clear();
            _ledValues.Clear();
            Console.WriteLine("驗證工具已停止。輸入目的地：Windows。");
        }
        if (!released || !stopped)
            throw new ProbeFailure("驗證工具未能完整關閉。請檢查接收端是否有按鍵或滑鼠按鈕卡住，並確認 Windows 藍牙狀態。");
    }

    private bool IsAdvertising
    {
        get
        {
            lock (_advertisingLock)
            {
                // Only HID requests the connectable advertisement; Battery publication is reported separately.
                return !_faulted && !_stopping &&
                    _hidAdvertising.Progress == AdvertisementProgress.Started &&
                    _provider.AdvertisementStatus == GattServiceProviderAdvertisementStatus.Started;
            }
        }
    }

    private static GattSubscribedClient? FindClient(GattLocalCharacteristic characteristic, string id) =>
        characteristic.SubscribedClients.FirstOrDefault(client =>
            client.Session.DeviceId.Id == id && client.Session.SessionStatus == GattSessionStatus.Active);

    private void AdvertisementChanged(GattServiceProvider sender, GattServiceProviderAdvertisementStatusChangedEventArgs args)
    {
        bool isHid = sender == _provider;
        StateChanged?.Invoke();
        if (isHid && (args.Status != GattServiceProviderAdvertisementStatus.Started || args.Error != BluetoothError.Success))
            InputUnavailable?.Invoke();
        string service = isHid ? "鍵鼠（HID）" : "電量（Battery）";
        string operation = isHid ? "廣播" : "發佈";
        string description = args.Status switch
        {
            GattServiceProviderAdvertisementStatus.Created => "已建立",
            GattServiceProviderAdvertisementStatus.Started => "已啟動",
            GattServiceProviderAdvertisementStatus.Aborted => "中止",
            GattServiceProviderAdvertisementStatus.Stopped => "已停止",
            GattServiceProviderAdvertisementStatus.StartedWithoutAllAdvertisementData => "已啟動但資料不完整",
            _ => "未知狀態"
        };
        string result = args.Error == BluetoothError.Success ? "未提供錯誤（Success）" : $"錯誤（{args.Error}）";
        Console.WriteLine($"服務：{service} | {operation}：{description}（{args.Status}） | 藍牙結果：{result}");
        string? failure = null;
        lock (_advertisingLock)
        {
            if (_stopping || _faulted)
                return;
            var lifecycle = isHid ? _hidAdvertising : _batteryAdvertising;
            var status = args.Status switch
            {
                GattServiceProviderAdvertisementStatus.Created => AdvertisementStatus.Created,
                GattServiceProviderAdvertisementStatus.Started => AdvertisementStatus.Started,
                GattServiceProviderAdvertisementStatus.Aborted => AdvertisementStatus.Aborted,
                GattServiceProviderAdvertisementStatus.Stopped => AdvertisementStatus.Stopped,
                _ => AdvertisementStatus.Incomplete
            };
            var previous = lifecycle.Progress;
            var progress = lifecycle.Observe(status, args.Error != BluetoothError.Success);
            if (!isHid)
            {
                if (progress == AdvertisementProgress.Started)
                    _batteryStarted.TrySetResult();
                else if (progress == AdvertisementProgress.Failed && previous != AdvertisementProgress.Failed)
                    Console.Error.WriteLine($"警告：電量服務（Battery）發佈失效：{description}（{args.Status} / {args.Error}）。鍵鼠廣播不受此狀態阻擋，但請在驗收紀錄註記。");
                return;
            }
            if (progress == AdvertisementProgress.Failed)
            {
                _faulted = true;
                string detail = args.Error switch
                {
                    BluetoothError.DisabledByPolicy => "Windows 明確回報系統原則禁止此操作。請洽系統管理員確認藍牙廣播原則。",
                    BluetoothError.RadioNotAvailable => "無法使用藍牙無線電。請檢查內建藍牙開關及裝置管理員狀態。",
                    BluetoothError.ResourceInUse => "藍牙資源使用中。請先關閉其他周邊廣播程式，再重新啟動 KeyHop。",
                    BluetoothError.Success => "Windows 未提供錯誤碼，不能據此判定是系統原則或權限問題。",
                    _ => $"Windows 回報藍牙錯誤：{args.Error}。請先檢查藍牙介面與廣播原則。"
                };
                failure = $"{service}廣播無法使用：{description}（{args.Status} / {args.Error}）。{detail}請勿繼續配對。";
            }
            else if (IsAdvertising)
            {
                _started.TrySetResult();
            }
            else if (progress == AdvertisementProgress.Waiting && status == AdvertisementStatus.Aborted)
            {
                Console.WriteLine($"服務：{service} | 等待廣播啟動（Started）；啟動途中可能出現 Aborted / Success，仍以 10 秒為逾時上限。");
            }
        }
        if (failure is not null)
        {
            Forget();
            _started.TrySetException(new ProbeFailure(failure));
            Console.Error.WriteLine($"錯誤：{failure}");
        }
    }

    private void SessionStatusChanged(GattSession sender, GattSessionStatusChangedEventArgs args)
    {
        if (args.Status != GattSessionStatus.Active)
        {
            Forget();
            Console.Error.WriteLine("警告：接收端已斷線，無法保證放開報告已送達。重新連線後須再次授權。");
        }
    }

    private void SubscriptionsChanged(GattLocalCharacteristic sender, object args)
    {
        try
        {
            string? id = Volatile.Read(ref _authorizedId);
            if (id is not null && (FindClient(_keyboard, id) is null || FindClient(_mouse, id) is null))
            {
                Forget();
                Console.Error.WriteLine("警告：報告訂閱已中斷，可能無法向遠端傳送放開報告；本機輸入仍留在 Windows。");
            }
            Console.WriteLine("HID 訂閱已變更。請重新整理接收端清單，檢查已配對的目標裝置。");
            StateChanged?.Invoke();
        }
        catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
        {
            _faulted = true;
            Forget();
            ProbeErrors.WritePlatformFailure("更新訂閱", exception);
        }
    }

    private async void ReadRequested(GattLocalCharacteristic sender, GattReadRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var request = await args.GetRequestAsync();
            if (request is null)
            {
                Console.Error.WriteLine("警告：GATT 讀取要求在回覆前已逾時。");
                return;
            }
            string id = args.Session.DeviceId.Id;
            bool authorized = id == Volatile.Read(ref _authorizedId) && IsAdvertising &&
                args.Session.SessionStatus == GattSessionStatus.Active && !_suspended.GetValueOrDefault(id);
            byte[] value = sender == _leds ? [_ledValues.GetValueOrDefault(id)]
                : sender == _keyboard
                    ? authorized ? Volatile.Read(ref _keyboardValue) : HidReports.Keyboard()
                    : authorized ? Volatile.Read(ref _mouseValue) : HidReports.Mouse();
            if (request.Offset > value.Length)
                request.RespondWithProtocolError(GattProtocolError.InvalidOffset);
            else
                request.RespondWithValue(Buffer(value.AsSpan((int)request.Offset).ToArray()));
        }
        catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
        {
            _faulted = true;
            Forget();
            ProbeErrors.WritePlatformFailure("GATT 讀取", exception);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void WriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var request = await args.GetRequestAsync();
            if (request is null)
            {
                Console.Error.WriteLine("警告：GATT 寫入要求在回覆前已逾時。");
                return;
            }
            if (request.Offset != 0 || request.Value.Length != 1)
            {
                RejectWrite(request, GattProtocolError.InvalidAttributeValueLength);
                return;
            }
            using var reader = DataReader.FromBuffer(request.Value);
            byte value = reader.ReadByte();
            string id = args.Session.DeviceId.Id;
            if (sender == _control)
            {
                if (value > 1)
                {
                    RejectWrite(request, AttValueNotAllowed);
                    return;
                }
                _suspended[id] = value == 0;
                if (value == 0 && id == Volatile.Read(ref _authorizedId))
                {
                    Forget();
                    Console.WriteLine("接收端已暫停 HID。恢復後須重新授權；本機輸入仍留在 Windows。");
                }
            }
            else
            {
                _ledValues[id] = (byte)(value & 0x1F);
            }
            if (request.Option == GattWriteOption.WriteWithResponse)
                request.Respond();
        }
        catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
        {
            _faulted = true;
            Forget();
            ProbeErrors.WritePlatformFailure("GATT 寫入", exception);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private static void RejectWrite(GattWriteRequest request, byte error)
    {
        Console.Error.WriteLine($"警告：已拒絕無效的 HID 寫入（ATT 錯誤碼 0x{error:X2}）。");
        if (request.Option == GattWriteOption.WriteWithResponse)
            request.RespondWithProtocolError(error);
    }

    private static async Task<GattLocalCharacteristic> CreateCharacteristicAsync(
        GattLocalService service, ushort uuid, GattCharacteristicProperties properties,
        byte[]? value, GattProtectionLevel protection, CancellationToken cancellationToken)
    {
        var parameters = new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = properties,
            ReadProtectionLevel = protection,
            WriteProtectionLevel = protection
        };
        if (value is not null)
            parameters.StaticValue = Buffer(value);
        var result = await service.CreateCharacteristicAsync(Uuid(uuid), parameters).AsTask(cancellationToken);
        if (result.Error != BluetoothError.Success || result.Characteristic is null)
            throw new ProbeFailure($"GATT 特徵 0x{uuid:X4} 建立失敗（{result.Error}）。");
        return result.Characteristic;
    }

    private static async Task AddReportReferenceAsync(
        GattLocalCharacteristic characteristic, byte id, byte type, CancellationToken cancellationToken)
    {
        var result = await characteristic.CreateDescriptorAsync(Uuid(0x2908), new GattLocalDescriptorParameters
        {
            StaticValue = Buffer([id, type]),
            ReadProtectionLevel = GattProtectionLevel.Plain
        }).AsTask(cancellationToken);
        if (result.Error != BluetoothError.Success)
            throw new ProbeFailure($"報告參照描述元建立失敗（{result.Error}）。");
    }

    private static Guid Uuid(ushort value) => new($"0000{value:x4}-0000-1000-8000-00805f9b34fb");

    private static IBuffer Buffer(byte[] value)
    {
        using var writer = new DataWriter();
        writer.WriteBytes(value);
        return writer.DetachBuffer();
    }

    private static string DisplayName(string name) =>
        string.IsNullOrWhiteSpace(name) ? "（未命名的接收端）" :
        new string(name.Where(character => !char.IsControl(character)).Take(80).ToArray());

    internal sealed class InputTarget : IInputTransport, IDisposable
    {
        private readonly GattHidPeripheral _owner;
        private readonly BluetoothLEDevice _device;
        private readonly string _id;
        private readonly GattSubscribedClient _keyboardClient;
        private readonly GattSubscribedClient _mouseClient;
        private readonly object _gate = new();
        private bool _disposed;

        internal InputTarget(GattHidPeripheral owner, BluetoothLEDevice device, string id)
        {
            _owner = owner;
            _device = device;
            _id = id;
            _keyboardClient = FindClient(owner._keyboard, id) ?? throw new ProbeFailure("接管前鍵盤訂閱已消失。");
            _mouseClient = FindClient(owner._mouse, id) ?? throw new ProbeFailure("接管前滑鼠訂閱已消失。");
            Name = DisplayName(device.Name);
            _device.ConnectionStatusChanged += ConnectionChanged;
        }

        public string Name { get; }

        public bool IsReady
        {
            get
            {
                lock (_gate)
                    return !_disposed && _id == Volatile.Read(ref _owner._authorizedId) && _owner.IsAdvertising &&
                        !_owner._suspended.GetValueOrDefault(_id) && _device.DeviceInformation.Pairing.IsPaired &&
                        _device.ConnectionStatus == BluetoothConnectionStatus.Connected &&
                        _keyboardClient.Session.SessionStatus == GattSessionStatus.Active &&
                        _mouseClient.Session.SessionStatus == GattSessionStatus.Active &&
                        FindClient(_owner._keyboard, _id) is not null && FindClient(_owner._mouse, _id) is not null;
            }
        }

        public Task SendAsync(InputReport report, CancellationToken cancellationToken)
        {
            if (!IsReady)
                throw new ProbeFailure("已失去接收端就緒狀態。");
            var characteristic = report.Kind == InputReportKind.Keyboard ? _owner._keyboard : _owner._mouse;
            var client = report.Kind == InputReportKind.Keyboard ? _keyboardClient : _mouseClient;
            return _owner.NotifyTargetAsync(characteristic, report.Data, _id, cancellationToken,
                requireAuthorization: true, pinnedClient: client);
        }

        public async Task<bool> ReleaseAsync(CancellationToken cancellationToken)
        {
            bool success = true;
            foreach (var (characteristic, client, report) in new[]
                { (_owner._keyboard, _keyboardClient, HidReports.Keyboard()), (_owner._mouse, _mouseClient, HidReports.Mouse()) })
            {
                try
                {
                    if (!_device.DeviceInformation.Pairing.IsPaired)
                        throw new ProbeFailure("原接收端已不再配對。");
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(InputRelay.SendTimeout);
                    // Neutral reports may target the old session after revocation, never a newly selected receiver.
                    await _owner.NotifyTargetAsync(characteristic, report, _id, timeout.Token,
                        requireAuthorization: false, pinnedClient: client);
                }
                catch (Exception exception) when (exception is ProbeFailure or OperationCanceledException ||
                    ProbeErrors.IsPlatformFailure(exception))
                {
                    success = false;
                    Console.Error.WriteLine($"警告：遠端放開報告未確認送達（HRESULT 0x{exception.HResult:X8}）。Windows 輸入不等待此回覆。");
                }
            }
            return success;
        }

        public string ConnectionDiagnostics()
        {
            lock (_gate)
            {
                if (_disposed)
                    return "BLE 連線參數：接收端已釋放，無法讀取。";
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                    return "BLE 連線參數：此 Windows 版本不提供讀取 API。";
                try
                {
                    return $"BLE 連線參數（僅讀取，未調整）：{LinkParameters(_device)}。";
                }
                catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
                {
                    return $"BLE 連線參數：讀取失敗（HRESULT 0x{exception.HResult:X8}）。";
                }
            }
        }

        private void ConnectionChanged(BluetoothLEDevice sender, object args)
        {
            try
            {
                lock (_gate)
                {
                    if (!_disposed && sender.ConnectionStatus != BluetoothConnectionStatus.Connected)
                        _owner.Forget();
                }
            }
            catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
            {
                _owner.Forget();
                ProbeErrors.WritePlatformFailure("檢查橋接連線", exception);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
                _disposed = true;
                _device.ConnectionStatusChanged -= ConnectionChanged;
                _device.Dispose();
            }
        }
    }
}
