using System.Collections.Concurrent;
using KeyHop.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace KeyHop.Probe;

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
    private readonly object _advertisingLock = new();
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

    private sealed record ReceiverCandidate(string Id, string Name);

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
            throw new ProbeFailure($"HID service creation failed: {result.Error}. Policy or platform restrictions may prevent this computer from using KeyHop.");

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
            throw new ProbeFailure($"Battery service creation failed: {battery.Error}.");
        // Fixed synthetic battery level for the probe, not the PC's measured charge.
        await CreateCharacteristicAsync(battery.ServiceProvider.Service, 0x2A19,
            GattCharacteristicProperties.Read, [100], GattProtectionLevel.Plain, timeout.Token);
        return new(result.ServiceProvider, battery.ServiceProvider, keyboard, mouse, leds, control);
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _advertisingRequested = true;
        _batteryProvider.StartAdvertising(new GattServiceProviderAdvertisingParameters
        {
            IsConnectable = true,
            IsDiscoverable = false
        });
        _provider.StartAdvertising(new GattServiceProviderAdvertisingParameters
        {
            IsConnectable = true,
            IsDiscoverable = true
        });
        try
        {
            await _started.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            if (!IsAdvertising)
                throw new ProbeFailure("Advertising was lost during startup. Pairing must not continue.");
        }
        catch (TimeoutException)
        {
            lock (_advertisingLock)
            {
                _faulted = true;
                throw new ProbeFailure($"Advertising did not start within 10 seconds (HID: {_hidAdvertising.LastStatus}; Battery: {_batteryAdvertising.LastStatus}). Windows did not confirm both services. Stop other BLE peripheral apps and check Bluetooth diagnostics; no specific cause has been established.");
            }
        }
    }

    public async Task ListReceiversAsync(CancellationToken cancellationToken)
    {
        _listed = [];
        var ids = _keyboard.SubscribedClients.Select(client => client.Session.DeviceId.Id)
            .Concat(_mouse.SubscribedClients.Select(client => client.Session.DeviceId.Id))
            .Distinct(StringComparer.Ordinal).ToArray();
        List<ReceiverCandidate> candidates = [];
        foreach (string id in ids)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var device = await BluetoothLEDevice.FromIdAsync(id).AsTask(timeout.Token);
            if (device is null)
                throw new ProbeFailure("Windows could not resolve a subscribed receiver. Reconnect and run receivers again.");
            string name = DisplayName(device.Name);
            candidates.Add(new(id, name));
            Console.WriteLine($"{candidates.Count}. {name} | Paired: {device.DeviceInformation.Pairing.IsPaired} | Keyboard: {FindClient(_keyboard, id) is not null} | Mouse: {FindClient(_mouse, id) is not null}");
        }
        _listed = candidates;
        if (candidates.Count == 0)
            Console.WriteLine("No HID subscribers. Pair the iPad, then wait for BOTH report subscriptions; pairing alone is not readiness.");
        else
            Console.WriteLine("Verify the receiver name against your physical iPad, then enter authorize <number>. Names alone are not identity proof.");
    }

    public async Task AuthorizeAsync(int number, CancellationToken cancellationToken)
    {
        if (number < 1 || number > _listed.Count)
            throw new ProbeFailure("Choose a number from the most recent receivers list.");
        var candidate = _listed[number - 1];
        if (Volatile.Read(ref _authorizedId) is not null)
        {
            bool released = await ReleaseAsync();
            Forget();
            if (!released)
                throw new ProbeFailure("Previous receiver release failed. Check for held input before selecting another receiver.");
        }
        var keyboard = FindClient(_keyboard, candidate.Id)
            ?? throw new ProbeFailure("The selected keyboard channel is no longer connected. Run receivers again.");
        Volatile.Write(ref _authorizedId, candidate.Id);
        var session = keyboard.Session;
        _authorizedSession = session;
        session.SessionStatusChanged += SessionStatusChanged;
        if (await GetStateAsync(cancellationToken) != ReceiverState.Ready)
        {
            Forget();
            throw new ProbeFailure("Authorization requires the same paired receiver on both active, non-suspended report channels.");
        }
        Console.WriteLine($"Authorized for this process only: {candidate.Name}. Input destination remains Windows; tests require explicit commands.");
    }

    public async Task<ReceiverState> GetStateAsync(CancellationToken cancellationToken)
    {
        string? id = Volatile.Read(ref _authorizedId);
        bool paired = false;
        if (id is not null && IsAdvertising)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var device = await BluetoothLEDevice.FromIdAsync(id).AsTask(timeout.Token);
            paired = device?.DeviceInformation.Pairing.IsPaired == true;
        }
        if (id != Volatile.Read(ref _authorizedId))
            return ReceiverState.AwaitingAuthorization;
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
            throw new ProbeFailure("Receiver readiness was lost. No test input was sent; local input remains in Windows.");
        string? id = Volatile.Read(ref _authorizedId);
        if (id is null)
            throw new ProbeFailure("Receiver authorization was revoked before notification.");
        var client = FindClient(characteristic, id);
        if (client is null || report.Length > client.MaxNotificationSize)
            throw new ProbeFailure("The authorized report channel is unavailable or its notification size is too small.");
        if (id != Volatile.Read(ref _authorizedId) || !IsAdvertising || _suspended.GetValueOrDefault(id))
            throw new ProbeFailure("Receiver readiness changed before notification. No new report was sent.");
        if (characteristic == _keyboard)
            Volatile.Write(ref _keyboardValue, report);
        else
            Volatile.Write(ref _mouseValue, report);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        // Never use the overload that notifies all subscribers.
        var result = await characteristic.NotifyValueAsync(Buffer(report), client).AsTask(timeout.Token);
        if (result.Status != GattCommunicationStatus.Success)
            throw new ProbeFailure($"Report notification failed: {result.Status}. Delivery and key release cannot be guaranteed.");
    }

    public async Task<bool> ReleaseAsync()
    {
        Volatile.Write(ref _keyboardValue, HidReports.Keyboard());
        Volatile.Write(ref _mouseValue, HidReports.Mouse());
        if (Volatile.Read(ref _authorizedId) is null)
        {
            Console.Error.WriteLine("WARNING: No authorized receiver; remote key/button release cannot be delivered.");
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
                Console.Error.WriteLine($"WARNING: Release failed. {exception.Message}");
                success = false;
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("WARNING: Release timed out; inspect the iPad for held keys/buttons.");
                success = false;
            }
            catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
            {
                ProbeErrors.WritePlatformFailure("Release", exception);
                success = false;
            }
        }
        if (!success)
            Forget();
        return success;
    }

    public void Forget()
    {
        Interlocked.Exchange(ref _authorizedId, null);
        var session = Interlocked.Exchange(ref _authorizedSession, null);
        if (session is not null)
            session.SessionStatusChanged -= SessionStatusChanged;
        Volatile.Write(ref _keyboardValue, HidReports.Keyboard());
        Volatile.Write(ref _mouseValue, HidReports.Mouse());
        Console.WriteLine("Authorization cleared. Input destination: Windows. Windows Bluetooth pairing is unchanged.");
    }

    public async ValueTask DisposeAsync()
    {
        if (_stopping)
            return;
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
                            ProbeErrors.WritePlatformFailure("Stop advertising", exception);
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
            Console.WriteLine("Probe stopped. Input destination: Windows.");
        }
        if (!released || !stopped)
            throw new ProbeFailure("Probe shutdown was incomplete. Inspect the receiver for held input and Windows Bluetooth state.");
    }

    private bool IsAdvertising
    {
        get
        {
            lock (_advertisingLock)
            {
                return !_faulted && !_stopping &&
                    _hidAdvertising.Progress == AdvertisementProgress.Started &&
                    _batteryAdvertising.Progress == AdvertisementProgress.Started &&
                    _provider.AdvertisementStatus == GattServiceProviderAdvertisementStatus.Started &&
                    _batteryProvider.AdvertisementStatus == GattServiceProviderAdvertisementStatus.Started;
            }
        }
    }

    private static GattSubscribedClient? FindClient(GattLocalCharacteristic characteristic, string id) =>
        characteristic.SubscribedClients.FirstOrDefault(client =>
            client.Session.DeviceId.Id == id && client.Session.SessionStatus == GattSessionStatus.Active);

    private void AdvertisementChanged(GattServiceProvider sender, GattServiceProviderAdvertisementStatusChangedEventArgs args)
    {
        string service = sender == _provider ? "HID" : "Battery";
        Console.WriteLine($"Service: {service} | Advertising: {args.Status} | Bluetooth result: {args.Error}");
        string? failure = null;
        lock (_advertisingLock)
        {
            if (_stopping || _faulted)
                return;
            var lifecycle = sender == _provider ? _hidAdvertising : _batteryAdvertising;
            var status = args.Status switch
            {
                GattServiceProviderAdvertisementStatus.Created => AdvertisementStatus.Created,
                GattServiceProviderAdvertisementStatus.Started => AdvertisementStatus.Started,
                GattServiceProviderAdvertisementStatus.Aborted => AdvertisementStatus.Aborted,
                GattServiceProviderAdvertisementStatus.Stopped => AdvertisementStatus.Stopped,
                _ => AdvertisementStatus.Incomplete
            };
            var progress = lifecycle.Observe(status, args.Error != BluetoothError.Success);
            if (progress == AdvertisementProgress.Failed)
            {
                _faulted = true;
                string detail = args.Error == BluetoothError.Success
                    ? "Windows supplied no error code; this does not establish a policy or permissions failure."
                    : $"Windows reported Bluetooth error: {args.Error}.";
                failure = $"{service} advertising unavailable: {args.Status} / {args.Error}. {detail} Pairing must not continue.";
            }
            else if (IsAdvertising)
            {
                _started.TrySetResult();
            }
            else if (progress == AdvertisementProgress.Waiting && status == AdvertisementStatus.Aborted)
            {
                Console.WriteLine($"Service: {service} | Waiting for Started; Aborted / Success can occur during startup (10-second timeout remains active).");
            }
        }
        if (failure is not null)
        {
            Forget();
            _started.TrySetException(new ProbeFailure(failure));
            Console.Error.WriteLine($"ERROR: {failure}");
        }
    }

    private void SessionStatusChanged(GattSession sender, GattSessionStatusChangedEventArgs args)
    {
        if (args.Status != GattSessionStatus.Active)
        {
            Forget();
            Console.Error.WriteLine("WARNING: Receiver disconnected. Release delivery cannot be guaranteed. Reauthorization is required.");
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
                Console.Error.WriteLine("WARNING: Report subscription lost. Remote release may be impossible; local input remains in Windows.");
            }
            Console.WriteLine("HID subscriptions changed. Use receivers/status to check the paired target.");
        }
        catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
        {
            _faulted = true;
            ProbeErrors.WritePlatformFailure("Subscription update", exception);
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
                Console.Error.WriteLine("WARNING: GATT read expired before it could be answered.");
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
            ProbeErrors.WritePlatformFailure("GATT read", exception);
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
                Console.Error.WriteLine("WARNING: GATT write expired before it could be answered.");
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
                    Console.WriteLine("Receiver suspended HID. Reauthorize after it resumes; local input remains in Windows.");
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
            ProbeErrors.WritePlatformFailure("GATT write", exception);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private static void RejectWrite(GattWriteRequest request, byte error)
    {
        Console.Error.WriteLine($"WARNING: Invalid HID write rejected (ATT error 0x{error:X2}).");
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
            throw new ProbeFailure($"GATT characteristic 0x{uuid:X4} creation failed: {result.Error}.");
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
            throw new ProbeFailure($"Report reference creation failed: {result.Error}.");
    }

    private static Guid Uuid(ushort value) => new($"0000{value:x4}-0000-1000-8000-00805f9b34fb");

    private static IBuffer Buffer(byte[] value)
    {
        using var writer = new DataWriter();
        writer.WriteBytes(value);
        return writer.DetachBuffer();
    }

    private static string DisplayName(string name) =>
        string.IsNullOrWhiteSpace(name) ? "(unnamed receiver)" :
        new string(name.Where(character => !char.IsControl(character)).Take(80).ToArray());
}
