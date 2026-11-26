using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace KeyHop.Probe;

internal static class AdapterCheck
{
    public static async Task VerifyAsync(CancellationToken cancellationToken)
    {
        var adapters = await DeviceInformation.FindAllAsync(BluetoothAdapter.GetDeviceSelector())
            .AsTask(cancellationToken);
        Console.WriteLine($"藍牙介面數量：{adapters.Count}");
        if (adapters.Count != 1)
            throw new ProbeFailure("必須只有一個藍牙介面。請只使用內建藍牙，不支援外接轉接器。");

        var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(cancellationToken)
            ?? throw new ProbeFailure("Windows 未提供預設藍牙介面。");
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

        Console.WriteLine("內建藍牙確認：仍需人工確認；支援周邊角色不代表一定是內建硬體。");
        Console.WriteLine("廣播原則：明確同意啟動服務後，才會檢查能否廣播。");
        Console.WriteLine("能力檢查通過；這不代表 iPad 相容性驗證已通過。");
    }
}
