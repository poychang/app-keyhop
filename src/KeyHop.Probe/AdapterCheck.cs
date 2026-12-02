using KeyHop.Core;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

// Both device enumerations pass additional property names across the WinRT ABI.
[assembly: WinRT.GeneratedWinRTExposedExternalType(typeof(List<string>))]

namespace KeyHop.Probe;

internal static class AdapterCheck
{
    public static async Task VerifyAsync(CancellationToken cancellationToken)
    {
        const string containerProperty = "System.Devices.ContainerId";
        var adapters = await DeviceInformation.FindAllAsync(BluetoothAdapter.GetDeviceSelector(), new List<string> { containerProperty })
            .AsTask(cancellationToken);
        Console.WriteLine($"藍牙介面數量：{adapters.Count}");
        if (adapters.Count == 0)
            throw new ProbeFailure("找不到藍牙介面。請確認內建藍牙已啟用且 Windows 已安裝驅動程式。");
        if (adapters.Count > 1)
            throw new ProbeFailure("找到多個藍牙介面，無法安全選擇。請移除外接轉接器，只保留內建藍牙後重試。");

        var info = adapters[0];
        info.Properties.TryGetValue(containerProperty, out var value);
        Report(StartupDiagnostic.AdapterLocation(info.EnclosureLocation?.InDock == true, value as Guid?));
        var adapter = await BluetoothAdapter.FromIdAsync(info.Id).AsTask(cancellationToken)
            ?? throw new ProbeFailure("已列出的藍牙介面無法使用。請重新執行 check。");
        Console.WriteLine($"支援低功耗藍牙（LE）：{(adapter.IsLowEnergySupported ? "是" : "否")}");
        Console.WriteLine($"支援 LE 周邊角色：{(adapter.IsPeripheralRoleSupported ? "是" : "否")}");
        if (!adapter.IsLowEnergySupported || !adapter.IsPeripheralRoleSupported)
            throw new ProbeFailure("此電腦無法提供 KeyHop 所需的 LE 周邊角色。");

        var radio = await adapter.GetRadioAsync().AsTask(cancellationToken)
            ?? throw new ProbeFailure("Windows 未提供藍牙無線電狀態。");
        string radioState = radio.State switch
        {
            RadioState.On => "已開啟",
            RadioState.Off => "已關閉",
            RadioState.Disabled => "已停用",
            _ => "未知狀態"
        };
        Console.WriteLine($"藍牙無線電狀態：{radioState}（{radio.State}）");
        if (radio.State != RadioState.On)
            throw new ProbeFailure("藍牙已關閉、停用或無法使用。KeyHop 不會變更無線電設定。");

        CheckAdvertisingPolicy();
        Console.WriteLine("基本能力檢查完成；只有明確啟動服務且 Windows 確認 HID 廣播後才會引導配對。");
    }

    private static void CheckAdvertisingPolicy()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\PolicyManager\current\device\Bluetooth");
            Report(StartupDiagnostic.AdvertisingPolicy(key?.GetValue("AllowAdvertising", null, RegistryValueOptions.DoNotExpandEnvironmentNames)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new ProbeFailure($"無法讀取 Windows 廣播原則（HRESULT 0x{exception.HResult:X8}）。請確認讀取權限；KeyHop 不會變更系統設定。");
        }
    }

    private static void Report(StartupDiagnostic diagnostic)
    {
        if (!diagnostic.CanContinue)
            throw new ProbeFailure(diagnostic.Message);
        Console.WriteLine(diagnostic.Message);
    }
}
