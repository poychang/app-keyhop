using System.Runtime.CompilerServices;
using KeyHop.Core;

namespace KeyHop.Probe;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args is ["--help"] or ["-h"])
        {
            PrintHelp();
            return 0;
        }
        if (args is not (["check"] or ["verify-gatt"] or ["serve", "--confirm-built-in"]))
        {
            Console.Error.WriteLine("ERROR: Invalid arguments. Use --help. Advertising requires: serve --confirm-built-in");
            return 2;
        }

        Console.WriteLine($"KeyHop stage-1 probe | Native AOT: {!RuntimeFeature.IsDynamicCodeSupported}");
        Console.WriteLine("Input destination: Windows. Physical input is NEVER captured by this probe.");
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                await AdapterCheck.VerifyAsync(timeout.Token);
            }
            if (args[0] == "check")
                return 0;

            await using var peripheral = await GattHidPeripheral.CreateAsync(cancellation.Token);
            if (args[0] == "verify-gatt")
            {
                Console.WriteLine("GATT schema created successfully. No advertising or input was sent.");
                return 0;
            }
            await peripheral.StartAsync(cancellation.Token);
            Console.WriteLine("Pair using iPad Settings > Bluetooth and Windows' own pairing prompts.");
            Console.WriteLine("Windows advertises its computer name, not necessarily KeyHop. Only accept the intended iPad.");
            Console.WriteLine("Commands: receivers, authorize <number>, status, text, move, click, wheel, release, forget, quit");
            Console.WriteLine("Use 'receivers' AFTER pairing; authorize only the iPad you are physically testing.");
            await CommandLoopAsync(peripheral, cancellation.Token);
            return 0;
        }
        catch (ProbeFailure exception)
        {
            Console.Error.WriteLine($"ERROR: {exception.Message}");
            return 1;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine(cancellation.IsCancellationRequested
                ? "Stopped by user. Local input remains in Windows."
                : "ERROR: Windows Bluetooth operation timed out. Local input remains in Windows.");
            return cancellation.IsCancellationRequested ? 0 : 1;
        }
        catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
        {
            ProbeErrors.WritePlatformFailure("Windows Bluetooth", exception);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static async Task CommandLoopAsync(GattHidPeripheral peripheral, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            Console.Write("> ");
            // Console.ReadLine can block synchronously; cancellation must still stop advertising.
            string? line = await Task.Run(Console.ReadLine, CancellationToken.None).WaitAsync(cancellationToken);
            if (line is null || line.Trim() == "quit")
                return;
            string[] command = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            try
            {
                switch (command)
                {
                    case ["receivers"]:
                        await peripheral.ListReceiversAsync(cancellationToken);
                        break;
                    case ["authorize", var number] when int.TryParse(number, out int index):
                        await peripheral.AuthorizeAsync(index, cancellationToken);
                        break;
                    case ["status"]:
                        Console.WriteLine($"Receiver state: {await peripheral.GetStateAsync(cancellationToken)}");
                        break;
                    case ["forget"]:
                        await peripheral.ReleaseAsync();
                        peripheral.Forget();
                        break;
                    case ["release"]:
                        if (!await peripheral.ReleaseAsync())
                            throw new ProbeFailure("Release could not be delivered. Check the iPad for held keys/buttons.");
                        break;
                    case ["text"] or ["move"] or ["click"] or ["wheel"]:
                        await RunSyntheticInputAsync(peripheral, command[0], cancellationToken);
                        break;
                    default:
                        Console.Error.WriteLine("ERROR: Unknown command. Use receivers, authorize <number>, status, text, move, click, wheel, release, forget, or quit.");
                        break;
                }
            }
            catch (ProbeFailure exception)
            {
                Console.Error.WriteLine($"ERROR: {exception.Message}");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                peripheral.Forget();
                Console.Error.WriteLine("ERROR: Bluetooth operation timed out. Recheck the receiver before authorizing again.");
            }
            catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
            {
                peripheral.Forget();
                ProbeErrors.WritePlatformFailure("Receiver operation", exception);
            }
        }
    }

    private static async Task RunSyntheticInputAsync(
        GattHidPeripheral peripheral, string command, CancellationToken cancellationToken)
    {
        if (await peripheral.GetStateAsync(cancellationToken) != ReceiverState.Ready)
            throw new ProbeFailure("The authorized paired receiver must have BOTH keyboard and mouse channels ready.");

        Console.WriteLine("Synthetic test starts in 3 seconds. Focus a disposable note or safe click target on the iPad. Ctrl+C stops.");
        await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        bool released;
        try
        {
            switch (command)
            {
                case "text":
                    (byte Modifier, byte Usage)[] keys = [(2, 0x0E), (0, 0x08), (0, 0x1C), (2, 0x0B), (0, 0x12), (0, 0x13)];
                    foreach (var key in keys)
                    {
                        await peripheral.SendKeyboardAsync(HidReports.Keyboard(key.Modifier, key.Usage), cancellationToken);
                        await Task.Delay(60, cancellationToken);
                        await peripheral.SendKeyboardAsync(HidReports.Keyboard(), cancellationToken);
                        await Task.Delay(60, cancellationToken);
                    }
                    break;
                case "move":
                    foreach (var (x, y) in new[] { (40, 0), (0, 40), (-40, 0), (0, -40) })
                    {
                        await peripheral.SendMouseAsync(HidReports.Mouse(x, y), cancellationToken);
                        await Task.Delay(250, cancellationToken);
                    }
                    break;
                case "click":
                    await peripheral.SendMouseAsync(HidReports.Mouse(buttons: 1), cancellationToken);
                    await Task.Delay(60, cancellationToken);
                    break;
                case "wheel":
                    await peripheral.SendMouseAsync(HidReports.Mouse(wheel: -1), cancellationToken);
                    break;
            }
        }
        finally
        {
            released = await peripheral.ReleaseAsync();
        }
        if (!released)
            throw new ProbeFailure("The test ended, but release delivery failed. Inspect the receiver before continuing.");
        Console.WriteLine("Windows notification operations completed. Confirm the actual result on the iPad; this is not delivery proof.");
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            KeyHop - stage-1 built-in Bluetooth / iPad feasibility probe

              KeyHop.Probe.exe check
                  Read adapter capabilities only; no advertising, pairing, or radio changes.
              KeyHop.Probe.exe verify-gatt
                  Check capabilities and create the HID GATT schema without advertising.
              KeyHop.Probe.exe serve --confirm-built-in
                  Opt in to HID advertising after verifying this PC uses built-in Bluetooth only.

            No physical input capture, persistent authorization, tray UI, or edge switching.
            Text test types the fixed word KeyHop (US keyboard layout); no Enter is sent.
            Use only a physical iPad and a disposable note/safe target for validation.
            Native AOT publishing and iPad keyboard + pointer + click tests must ALL pass
            before the full application is developed. No iPad compatibility is claimed yet.
            """);
    }
}
