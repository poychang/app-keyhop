namespace KeyHop.Core;

public static class AdvertisementStartup
{
    public static async Task<bool> WaitAsync(
        Task hidStarted, Task batteryStarted, Func<bool> isAdvertising, CancellationToken cancellationToken)
    {
        await hidStarted.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        if (!isAdvertising())
            return false;

        // Battery publication is optional, but must not hide HID failure while waiting.
        await Task.WhenAny(batteryStarted, Task.Delay(TimeSpan.FromSeconds(2), cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        return isAdvertising();
    }
}
