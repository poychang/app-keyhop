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
        Console.WriteLine($"Bluetooth adapter count: {adapters.Count}");
        if (adapters.Count != 1)
            throw new ProbeFailure("Exactly one adapter is required. Use only the built-in adapter; external adapters are not supported.");

        var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(cancellationToken)
            ?? throw new ProbeFailure("Windows did not provide a default Bluetooth adapter.");
        Console.WriteLine($"Bluetooth LE supported: {adapter.IsLowEnergySupported}");
        Console.WriteLine($"LE peripheral role supported: {adapter.IsPeripheralRoleSupported}");
        if (!adapter.IsLowEnergySupported || !adapter.IsPeripheralRoleSupported)
            throw new ProbeFailure("This computer cannot provide KeyHop's required LE peripheral role.");

        var radio = await adapter.GetRadioAsync().AsTask(cancellationToken)
            ?? throw new ProbeFailure("Windows did not expose the Bluetooth radio state.");
        Console.WriteLine($"Bluetooth radio state: {radio.State}");
        if (radio.State != RadioState.On)
            throw new ProbeFailure("Bluetooth is off, disabled, or unavailable. KeyHop will not change radio settings.");

        Console.WriteLine("Built-in adapter identity: requires operator verification; role support alone is not proof.");
        Console.WriteLine("Advertising policy: not checked until opt-in service startup.");
        Console.WriteLine("Capability check passed; this is NOT an iPad compatibility result.");
    }
}
