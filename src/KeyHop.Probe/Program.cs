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
        if (args is not (["check"] or ["paired"] or ["verify-gatt"] or ["verify-input"] or ["forget"] or
            ["serve", "--confirm-built-in"] or ["bridge", "--confirm-built-in", "--enable-input"]))
        {
            Console.Error.WriteLine("錯誤：參數無效。廣播測試須用 serve --confirm-built-in；實體橋接須用 bridge --confirm-built-in --enable-input。");
            return 2;
        }
        bool bridgeMode = args[0] == "bridge";
        if (bridgeMode && (Console.IsInputRedirected || Console.IsOutputRedirected))
        {
            Console.Error.WriteLine("錯誤：實體橋接必須在可互動的主控台執行，不接受重新導向輸入或輸出。");
            return 2;
        }

        Console.WriteLine($"KeyHop 第五階段：連線狀態與復原 | Native AOT：{(!RuntimeFeature.IsDynamicCodeSupported ? "是" : "否")}");
        Console.WriteLine(bridgeMode
            ? "輸入目的地：Windows。橋接模式已明確啟用；仍須授權接收端並由邊緣推出或按 Ctrl+Alt+F9，才會轉送實體輸入。"
            : "輸入目的地：Windows。此模式不會攔截實體鍵盤或滑鼠輸入。");
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            if (args is ["verify-input"])
            {
                await WindowsInputBridge.VerifyAsync(cancellation.Token);
                return 0;
            }
            if (args is ["forget"])
            {
                ClearRemembered(UserStore());
                Console.WriteLine("未開啟藍牙；不變更其他執行中程序的授權。");
                return 0;
            }
            if (args is ["paired"])
            {
                var paired = await GattHidPeripheral.GetPairedReceiversAsync(cancellation.Token);
                Console.WriteLine($"Windows 已配對的 BLE 裝置數量：{paired.Count}。此清單不代表 HID 通道已就緒或已授權。");
                Console.WriteLine("已連線的 BLE 裝置共用同一顆內建藍牙無線電；連線參數只讀取、不調整。");
                foreach (var device in paired)
                {
                    string? link = device.Connected == true
                        ? await GattHidPeripheral.DescribeLinkAsync(device.Id, cancellation.Token)
                        : null;
                    Console.WriteLine(link is null
                        ? $"{device.Name} | Windows LE：{device.ConnectionDescription}"
                        : $"{device.Name} | Windows LE：{device.ConnectionDescription} | {link}");
                }
                return 0;
            }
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
            var store = UserStore();
            bool remembered = LoadRemembered(store) is not null;
            await peripheral.StartAsync(cancellation.Token);
            Console.WriteLine($"配對步驟：請在 iPad「設定 > 藍牙」尋找這台電腦（Windows 電腦名稱：{Environment.MachineName}），不一定顯示 KeyHop。");
            Console.WriteLine("若有同名項目，不要按名稱或排列順序猜測。可先 quit 對照停止廣播前後的清單，再啟動本工具，尋找隨 HID 廣播新出現的項目。已配對項目可能保留。");
            Console.WriteLine("只接受手上 iPad 與本機對應的系統配對提示；若顯示驗證碼，兩端須相符。執行 receivers 確認 BLE 鍵鼠皆已訂閱；無法辨識時請停止，不授權。");
            Console.WriteLine(remembered ? "已有記住的接收端；僅可手動授權該接收端，或用 forget 移除記錄。" : "尚未記住接收端。授權後可選擇 remember。");
            PrintCommands();
            Console.WriteLine("完成配對後再執行 receivers；只授權手上正在測試的 iPad。");
            await using WindowsInputBridge? bridge = bridgeMode
                ? await WindowsInputBridge.StartAsync(peripheral, cancellation.Token) : null;
            await using var monitor = bridge is null ? null
                : new ConnectionMonitor(peripheral, bridge, () => LoadRemembered(store));
            if (bridge is not null)
            {
                // Handlers run on the input thread; hand off so cancellation and Bluetooth never block it.
                bridge.QuitRequested += () => _ = Task.Run(cancellation.Cancel);
                bridge.AuthorizeRequested += () => _ = Task.Run(
                    () => AuthorizeFromTrayAsync(peripheral, bridge, store, cancellation.Token));
                Console.WriteLine("系統匣圖示已啟用：顯示輸入目的地與接收端狀態；點選圖示可授權已重新連線的已記住 iPad，或結束 KeyHop。");
            }
            await CommandLoopAsync(peripheral, store, bridge, cancellation.Token);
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
            ProbeErrors.WritePlatformFailure("Windows 操作", exception);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static RememberedReceiver UserStore()
    {
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(folder))
            throw new ProbeFailure("無法取得目前使用者的本機設定目錄；不會將裝置記錄寫入共用位置。");
        return new(Path.Combine(folder, "KeyHop", "receiver.dat"));
    }

    private static byte[]? LoadRemembered(RememberedReceiver store)
    {
        try { return store.Load(); }
        catch (Exception ex) when (ProbeErrors.IsStorageFailure(ex))
        {
            throw new ProbeFailure($"無法讀取接收端記錄（HRESULT 0x{ex.HResult:X8}）。請檢查個人設定目錄權限，或用 KeyHop.Probe.exe forget 移除損壞的記錄。");
        }
    }

    private static void ClearRemembered(RememberedReceiver store)
    {
        try { store.Clear(); }
        catch (Exception ex) when (ProbeErrors.IsStorageFailure(ex))
        {
            throw new ProbeFailure($"無法移除接收端記錄（HRESULT 0x{ex.HResult:X8}）。請檢查個人設定目錄的寫入權限。");
        }
        Console.WriteLine("目前使用者沒有已記住的接收端。Windows 系統配對保持不變。");
    }

    private static async Task AuthorizeFromTrayAsync(GattHidPeripheral peripheral, WindowsInputBridge bridge,
        RememberedReceiver store, CancellationToken cancellationToken)
    {
        try
        {
            using var inputOperation = await bridge.PauseAsync();
            byte[] remembered = LoadRemembered(store)
                ?? throw new ProbeFailure("尚未記住接收端。請先在主控台用 receivers、authorize 核對並授權，再執行 remember。");
            await peripheral.AuthorizeRememberedAsync(remembered, cancellationToken);
            bridge.UpdateStatus(null, new("已授權 iPad。輸入仍在 Windows，由邊緣推出或 Ctrl+Alt+F9 才會切換。", false));
        }
        catch (ProbeFailure exception)
        {
            Console.Error.WriteLine($"錯誤：{exception.Message}");
            bridge.UpdateStatus(null, new($"無法授權：{exception.Message}", true));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (OperationCanceledException)
        {
            peripheral.Forget();
            Console.Error.WriteLine("錯誤：藍牙操作逾時。請先重新確認接收端狀態，再進行授權。");
        }
        catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
        {
            peripheral.Forget();
            ProbeErrors.WritePlatformFailure("接收端授權", exception);
        }
    }

    private static string DescribeEntry(EntryPlacement placement) => placement == EntryPlacement.Corner
        ? "上方角落（左側進入時為右上角，右側進入時為左上角），並做 1 計數的左、上、右、下微動"
        : "依 Windows 游標的垂直位置";

    private static string DescribeEdge(WindowsInputBridge bridge) => bridge.AutoEdge
        ? $"自動（左右兩側皆可；Ctrl+Alt+F9 使用{DescribeEdge(bridge.SelectedEdge)}）"
        : DescribeEdge(bridge.SelectedEdge);

    private static string DescribeEdge(InputEdge edge) => edge switch
    {
        InputEdge.Left => "左側",
        InputEdge.Right => "右側",
        _ => throw new ArgumentOutOfRangeException(nameof(edge))
    };

    private static bool TryParseEdge(string value, out InputEdge edge)
    {
        if (value.Equals("left", StringComparison.OrdinalIgnoreCase))
            edge = InputEdge.Left;
        else if (value.Equals("right", StringComparison.OrdinalIgnoreCase))
            edge = InputEdge.Right;
        else
        {
            edge = default;
            return false;
        }
        return true;
    }

    private static async Task CommandLoopAsync(GattHidPeripheral peripheral, RememberedReceiver store,
        WindowsInputBridge? bridge, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            Console.Write("> ");
            // Console.ReadLine can block synchronously; cancellation must still stop advertising.
            string? line = await Task.Run(Console.ReadLine, CancellationToken.None).WaitAsync(cancellationToken);
            if (line is null || line.Trim() == "quit")
            {
                bridge?.ReturnLocal(InputStopReason.Stopped);
                return;
            }
            string[] command = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            try
            {
                bool requiresLocal = command is ["authorize", ..] or ["forget"] or ["release"] or
                    ["text"] or ["click"] or ["move", ..] or ["wheel", ..] or ["local"] or ["edge", ..];
                using var inputOperation = bridge is not null && requiresLocal ? await bridge.PauseAsync() : null;
                switch (command)
                {
                    case ["receivers"]:
                        await peripheral.ListReceiversAsync(LoadRemembered(store), cancellationToken);
                        break;
                    case ["authorize", var number] when int.TryParse(number, out int index):
                        await peripheral.AuthorizeAsync(index, LoadRemembered(store), cancellationToken);
                        break;
                    case ["remember"]:
                        await peripheral.RememberAsync(store, cancellationToken);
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
                        byte[]? remembered = LoadRemembered(store);
                        Console.WriteLine($"本次授權：{(peripheral.HasAuthorization ? "有" : "無")} | 已記住接收端：{(remembered is null ? "無" : "有")} | 實體輸入目的地：{(bridge?.IsRemote == true ? "已授權接收端" : "Windows")}");
                        if (bridge is not null)
                            Console.WriteLine(bridge.IsAvailable
                                ? $"邊緣切換：{DescribeEdge(bridge)}；Ctrl+Alt+F9 手動切換，Ctrl+Alt+F10 強制返回。"
                                : "實體橋接已停用；請 quit 後重新啟動。");
                        Console.WriteLine(peripheral.IsBatteryPublished
                            ? "電量服務（Battery）：已發佈（Started）"
                            : "電量服務（Battery）：未確認發佈；不阻擋鍵鼠測試，請在驗收紀錄註記。");
                        await peripheral.ListReceiversAsync(remembered, cancellationToken, numbered: false);
                        break;
                    case ["forget"]:
                        try
                        {
                            if (peripheral.HasAuthorization)
                                await peripheral.ReleaseAsync();
                        }
                        finally
                        {
                            peripheral.Forget();
                            ClearRemembered(store);
                        }
                        break;
                    case ["release"]:
                        if (!await peripheral.ReleaseAsync())
                            throw new ProbeFailure("無法送達放開報告。請檢查 iPad 是否仍有按鍵或滑鼠按鈕卡住。");
                        break;
                    case ["text"] or ["click"] or ["move", ..] or ["wheel", ..]:
                        await RunSyntheticInputAsync(peripheral, command, cancellationToken);
                        break;
                    case ["local"]:
                        Console.WriteLine("實體輸入目的地：Windows。");
                        break;
                    case ["edge"] when bridge is not null:
                        Console.WriteLine($"目前切換邊緣：{DescribeEdge(bridge)}（多螢幕時為整體桌面的最左／最右側）。");
                        Console.WriteLine(bridge.EdgeDiagnostics());
                        break;
                    case ["edge", var mode] when bridge is not null && mode.Equals("auto", StringComparison.OrdinalIgnoreCase):
                        bridge.SetEdge(null);
                        Console.WriteLine($"切換邊緣已設為：{DescribeEdge(bridge)}。");
                        break;
                    case ["edge", var side] when bridge is not null && TryParseEdge(side, out var edge):
                        bridge.SetEdge(edge);
                        Console.WriteLine($"切換邊緣已固定為：{DescribeEdge(edge)}。");
                        break;
                    case ["ipad-height"] when bridge is not null:
                        Console.WriteLine($"進入 iPad 時的垂直定位高度：{bridge.ReceiverHeight} 計數（預設 {EdgeSwitchTracker.DefaultReceiverHeight}；僅為估計值，需依實際落點調整）。");
                        break;
                    case ["ipad-height", var heightText] when bridge is not null:
                        if (!int.TryParse(heightText, out int heightCounts))
                            throw new ProbeFailure($"ipad-height 用法：ipad-height 或 ipad-height <計數>；計數須為 {EdgeSwitchTracker.MinimumReceiverHeight} 到 {EdgeSwitchTracker.MaximumReceiverHeight} 的整數。");
                        bridge.SetReceiverHeight(heightCounts);
                        Console.WriteLine($"進入 iPad 時的垂直定位高度已設為 {heightCounts} 計數（本次執行有效）。");
                        break;
                    case ["ipad-entry"] when bridge is not null:
                        Console.WriteLine($"進入 iPad 的起點模式：{DescribeEntry(bridge.EntryPlacementMode)}（corner＝一律從上方角落開始；relative＝依 Windows 游標的垂直位置）。");
                        break;
                    case ["ipad-entry", var placementText] when bridge is not null:
                        EntryPlacement placement = placementText.ToLowerInvariant() switch
                        {
                            "corner" => EntryPlacement.Corner,
                            "relative" => EntryPlacement.Relative,
                            _ => throw new ProbeFailure("ipad-entry 用法：ipad-entry 查看；ipad-entry corner 一律從上方角落開始（預設）；ipad-entry relative 依垂直位置進入。")
                        };
                        bridge.SetEntryPlacement(placement);
                        Console.WriteLine($"進入 iPad 的起點模式已設為：{DescribeEntry(placement)}（本次執行有效）。");
                        break;
                    case ["edge", ..]:
                        throw new ProbeFailure("edge 用法：edge 查看目前邊緣；edge auto 左右自動偵測（預設）；edge <left|right> 固定單一邊緣。設定只套用於目前橋接程序。");
                    default:
                        bridge?.ReturnLocal();
                        Console.Error.WriteLine("錯誤：無法辨識指令。可用指令：receivers、authorize <編號>、remember、status、local、edge [auto|left|right]、ipad-height [計數]、ipad-entry [corner|relative]、text、move [X Y]、click、wheel [刻度]、release、forget、quit。");
                        break;
                }
            }
            catch (ProbeFailure exception)
            {
                bridge?.ReturnLocal();
                Console.Error.WriteLine($"錯誤：{exception.Message}");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                bridge?.ReturnLocal();
                peripheral.Forget();
                Console.Error.WriteLine("錯誤：藍牙操作逾時。請先重新確認接收端狀態，再進行授權。");
            }
            catch (Exception exception) when (ProbeErrors.IsPlatformFailure(exception))
            {
                bridge?.ReturnLocal();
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
            KeyHop（鍵躍）－第五階段：連線狀態與復原

              KeyHop.Probe.exe check
                  只讀取藍牙能力、硬體識別線索與廣播原則；不廣播、不變更設定。
              KeyHop.Probe.exe verify-gatt
                  檢查藍牙能力並建立 HID GATT 服務結構，不啟動廣播。
              KeyHop.Probe.exe verify-input
                  驗證 Win32 結構、隱藏視窗訊息迴圈及合成滑鼠轉送；不安裝 Hook、不廣播。
              KeyHop.Probe.exe paired
                  只列出 Windows 已配對的 BLE 裝置、連線狀態，以及已連線裝置的連線參數（唯讀）；不廣播或配對。
              KeyHop.Probe.exe serve --confirm-built-in
                  只啟動 HID 廣播及固定輸入測試，不攔截實體輸入。
              KeyHop.Probe.exe bridge --confirm-built-in --enable-input
                  明確啟用實體鍵鼠橋接；須使用內建藍牙、單一螢幕及互動主控台。
                  預設自動偵測：從桌面最左或最右側持續推出即進入 iPad，並從 iPad 對側持續推回；Ctrl+Alt+F10 強制返回。
                  Ctrl+Alt+F9 保留為手動切換；互動指令 edge 可改為固定單一邊緣（edge left／right）或恢復 edge auto。
              KeyHop.Probe.exe forget
                  移除目前使用者記住的接收端；不開啟藍牙、不解除系統配對。

            記住裝置不等於授權。每次連線仍須人工授權，不自動接管實體輸入。
            bridge 以外的模式不安裝輸入 Hook。系統保留操作與安全桌面不承諾轉送。
            實體鍵盤先以英文／US 配置驗收；輸入法與快捷鍵由 iPad 處理，不傳送 Windows 組字結果。
            文字測試會輸入固定字串 KeyHop（美式鍵盤配置），不會按 Enter。
            請使用實體 iPad，以及可丟棄的備忘錄或安全的點擊目標。
            僅針對已驗收的本機組合；不代表所有 iPad／iPadOS 均已驗證。
            """);
        PrintCommands();
    }

    private static void PrintCommands()
    {
        Console.WriteLine("""
            互動指令（啟動 serve 或 bridge 後使用）：
              receivers         列出已配對 BLE 裝置及 HID 訂閱者，分別顯示連線、通道與授權
              authorize <編號>  授權指定接收端，例如 authorize 1
              remember          記住已授權且就緒的接收端，但不自動授權
              status            查看接收端狀態
              local             立即返回 Windows，然後等待遠端放開報告結束
              edge              查看目前切換邊緣（bridge）
              edge auto         左右兩側自動偵測（bridge，預設）
              edge <方向>       固定 left 或 right（bridge，本次執行有效）
              ipad-height [N]   查看或設定進入 iPad 時垂直定位的高度計數（bridge，預設 600，本次執行有效；relative 模式使用）
              ipad-entry [模式] 查看或設定進入 iPad 的起點：corner（預設，一律從上方角落開始）或 relative（依垂直位置）
              text              測試固定文字 KeyHop
              move              四方向小圈，每段間隔 1 秒，總位移量為 0
              move <X> <Y>      相對移動後停住，不點擊；正 X 向右、正 Y 向下
                                各軸 -2000 到 2000，不可同時為 0；例如 move 300 300
              click             在目前游標位置按一下左鍵，不會移動游標
              wheel [刻度]      捲動游標下方內容，不會移動游標；預設 -1
                                刻度 -20 到 20，不可為 0；例如 wheel -5
              release           嘗試放開全部按鍵與滑鼠按鈕
              forget            嘗試放開輸入，清除本次授權與已記住的接收端，不解除系統配對
              quit              停止驗證工具
            """);
    }
}
