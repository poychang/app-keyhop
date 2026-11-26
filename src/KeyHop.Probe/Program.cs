using System.Runtime.CompilerServices;
using System.Text;
using KeyHop.Core;

namespace KeyHop.Probe;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        if (args.Length == 0 || args is ["--help"] or ["-h"])
        {
            PrintHelp();
            return 0;
        }
        if (args is not (["check"] or ["verify-gatt"] or ["serve", "--confirm-built-in"]))
        {
            Console.Error.WriteLine("錯誤：參數無效。請用 --help 查看說明；啟動廣播須使用：serve --confirm-built-in");
            return 2;
        }

        Console.WriteLine($"KeyHop 第一階段驗證工具 | Native AOT：{(!RuntimeFeature.IsDynamicCodeSupported ? "是" : "否")}");
        Console.WriteLine("輸入目的地：Windows。本工具不會攔截實體鍵盤或滑鼠輸入。");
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
                Console.WriteLine("GATT 服務結構建立成功。未啟動廣播，也未傳送輸入。");
                return 0;
            }
            await peripheral.StartAsync(cancellation.Token);
            Console.WriteLine("請在 iPad「設定 > 藍牙」進行配對，並依 Windows 的系統提示操作。");
            Console.WriteLine("Windows 廣播的是電腦名稱，不一定是 KeyHop。請只接受預期 iPad 的配對。");
            PrintCommands();
            Console.WriteLine("完成配對後再執行 receivers；只授權手上正在測試的 iPad。");
            await CommandLoopAsync(peripheral, cancellation.Token);
            return 0;
        }
        catch (ProbeFailure exception)
        {
            Console.Error.WriteLine($"錯誤：{exception.Message}");
            return 1;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine(cancellation.IsCancellationRequested
                ? "使用者已停止驗證。本機輸入仍留在 Windows。"
                : "錯誤：Windows 藍牙操作逾時。本機輸入仍留在 Windows。");
            return cancellation.IsCancellationRequested ? 0 : 1;
        }
        catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
        {
            ProbeErrors.WritePlatformFailure("Windows 藍牙操作", exception);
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
                        var state = await peripheral.GetStateAsync(cancellationToken);
                        string description = state switch
                        {
                            ReceiverState.Unavailable => "無法使用",
                            ReceiverState.AwaitingAuthorization => "等待授權",
                            ReceiverState.AwaitingPairing => "等待配對",
                            ReceiverState.AwaitingChannels => "等待鍵盤與滑鼠通道",
                            ReceiverState.Suspended => "已暫停",
                            ReceiverState.Ready => "已就緒",
                            _ => "未知狀態"
                        };
                        Console.WriteLine($"接收端狀態：{description}（{state}）");
                        Console.WriteLine(peripheral.IsBatteryPublished
                            ? "電量服務（Battery）：已發佈（Started）"
                            : "電量服務（Battery）：未確認發佈；不阻擋鍵鼠測試，請在驗收紀錄註記。");
                        break;
                    case ["forget"]:
                        await peripheral.ReleaseAsync();
                        peripheral.Forget();
                        break;
                    case ["release"]:
                        if (!await peripheral.ReleaseAsync())
                            throw new ProbeFailure("無法送達放開報告。請檢查 iPad 是否仍有按鍵或滑鼠按鈕卡住。");
                        break;
                    case ["text"] or ["click"] or ["move", ..] or ["wheel", ..]:
                        await RunSyntheticInputAsync(peripheral, command, cancellationToken);
                        break;
                    default:
                        Console.Error.WriteLine("錯誤：無法辨識指令。可用指令：receivers、authorize <編號>、status、text、move [X Y]、click、wheel [刻度]、release、forget、quit。");
                        break;
                }
            }
            catch (ProbeFailure exception)
            {
                Console.Error.WriteLine($"錯誤：{exception.Message}");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                peripheral.Forget();
                Console.Error.WriteLine("錯誤：藍牙操作逾時。請先重新確認接收端狀態，再進行授權。");
            }
            catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
            {
                peripheral.Forget();
                ProbeErrors.WritePlatformFailure("接收端操作", exception);
            }
        }
    }

    private static byte[][]? CreateMouseTestReports(string[] command)
    {
        string usage = command[0] == "move"
            ? $"move 用法：move 或 move <X> <Y>；X、Y 須為 {-MouseTestReports.MaximumMovement} 到 {MouseTestReports.MaximumMovement} 的整數，且不可同時為 0。例如 move 300 300。"
            : $"wheel 用法：wheel 或 wheel <刻度>；刻度須為 {-MouseTestReports.MaximumWheelSteps} 到 {MouseTestReports.MaximumWheelSteps} 的非零整數。例如 wheel -5。";
        try
        {
            return command switch
            {
                ["text"] or ["move"] or ["click"] or ["wheel"] => null,
                ["move", var x, var y] when int.TryParse(x, out int dx) && int.TryParse(y, out int dy) =>
                    MouseTestReports.Move(dx, dy),
                ["wheel", var value] when int.TryParse(value, out int steps) =>
                    MouseTestReports.Wheel(steps),
                _ => throw new ProbeFailure(usage)
            };
        }
        catch (ArgumentException)
        {
            throw new ProbeFailure(usage);
        }
    }

    private static async Task RunSyntheticInputAsync(
        GattHidPeripheral peripheral, string[] command, CancellationToken cancellationToken)
    {
        byte[][]? mouseReports = CreateMouseTestReports(command);
        if (await peripheral.GetStateAsync(cancellationToken) != ReceiverState.Ready)
            throw new ProbeFailure("接收端必須已配對並獲得授權，而且鍵盤與滑鼠通道都已就緒。");

        switch (command[0])
        {
            case "move" when mouseReports is not null:
                Console.WriteLine($"相對位移：X={command[1]}、Y={command[2]}，分成 {mouseReports.Length} 份小步報告；正 X 向右、正 Y 向下。完成後不送反向返回位移，也不點擊。這不是像素或絕對座標。");
                break;
            case "move":
                Console.WriteLine("四方向小圈測試：右、下、左、上各 40 單位，每段間隔 1 秒，總位移量為 0。若要移離角落並停住，請改用 move 300 300。");
                break;
            case "click":
                Console.WriteLine("左鍵會在游標目前位置點擊，不會移動游標。請先用 move <X> <Y> 對準安全目標；若游標仍完全不動，請按 Ctrl+C 停止，不要把點擊視為已通過。");
                break;
            case "wheel":
                Console.WriteLine($"滾輪測試：{(mouseReports is null ? "-1" : command[1])} 刻度；不會移動游標。請將游標移到可捲動內容內，觀察內容而非游標；正負方向由 iPad 的捲動設定決定。");
                break;
        }
        Console.WriteLine("固定輸入測試將在 3 秒後開始。請在 iPad 開啟可丟棄的備忘錄或安全的點擊目標。按 Ctrl+C 可停止。");
        await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        bool released;
        try
        {
            if (mouseReports is not null)
            {
                foreach (byte[] report in mouseReports)
                {
                    await peripheral.SendMouseAsync(report, cancellationToken);
                    await Task.Delay(command[0] == "move" ? 80 : 150, cancellationToken);
                }
            }
            else
            {
                switch (command[0])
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
                            Console.WriteLine($"小圈測試位移：X={x}、Y={y}。請觀察此段是否有移動。");
                            await peripheral.SendMouseAsync(HidReports.Mouse(x, y), cancellationToken);
                            await Task.Delay(1000, cancellationToken);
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
        }
        finally
        {
            released = await peripheral.ReleaseAsync();
        }
        if (!released)
            throw new ProbeFailure("測試已結束，但放開報告傳送失敗。請先檢查接收端，再繼續操作。");
        Console.WriteLine("Windows 通知操作已完成。請在 iPad 確認實際結果；這不代表接收端一定已收到輸入。");
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            KeyHop（鍵躍）－第一階段：內建藍牙與 iPad 可行性驗證

              KeyHop.Probe.exe check
                  只讀取藍牙能力；不廣播、不配對，也不變更藍牙開關。
              KeyHop.Probe.exe verify-gatt
                  檢查藍牙能力並建立 HID GATT 服務結構，不啟動廣播。
              KeyHop.Probe.exe serve --confirm-built-in
                  確認電腦只使用內建藍牙後，明確同意啟動 HID 廣播。

            本工具不攔截實體輸入、不儲存授權，也沒有系統匣介面或邊緣切換。
            文字測試會輸入固定字串 KeyHop（美式鍵盤配置），不會按 Enter。
            請使用實體 iPad，以及可丟棄的備忘錄或安全的點擊目標。
            Native AOT 發佈及 iPad 文字、游標移動、點擊測試必須全部通過，
            才能繼續開發完整應用程式。目前尚未宣稱支援 iPad。
            """);
        PrintCommands();
    }

    private static void PrintCommands()
    {
        Console.WriteLine("""
            互動指令（啟動 serve 後使用）：
              receivers         列出已訂閱 HID 報告的接收端
              authorize <編號>  授權指定接收端，例如 authorize 1
              status            查看接收端狀態
              text              測試固定文字 KeyHop
              move              四方向小圈，每段間隔 1 秒，總位移量為 0
              move <X> <Y>      相對移動後停住，不點擊；正 X 向右、正 Y 向下
                                各軸 -2000 到 2000，不可同時為 0；例如 move 300 300
              click             在目前游標位置按一下左鍵，不會移動游標
              wheel [刻度]      捲動游標下方內容，不會移動游標；預設 -1
                                刻度 -20 到 20，不可為 0；例如 wheel -5
              release           嘗試放開全部按鍵與滑鼠按鈕
              forget            嘗試放開輸入並清除此程序的授權，不移除系統配對
              quit              停止驗證工具
            """);
    }
}
