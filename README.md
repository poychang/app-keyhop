# KeyHop（鍵躍）

以 Windows 內建藍牙提供 BLE 鍵盤與滑鼠，讓另一臺裝置免裝 App 接收輸入。

**進度：第 1、2 階段已依操作者回報結案；第 3 階段已實作，操作者確認可連線並移動滑鼠。現正處理回報的延遲與順暢度，完成實機複驗後再進入第 4 階段。**
`bridge` 可明確啟用實體鍵鼠橋接；原本的 `serve` 仍只做指令式測試。尚未加入邊緣切換、系統匣或 Fluent 2 介面，也不宣稱所有 iPad／iPadOS 均相容。

## 第 3 階段：實體鍵鼠橋接

先在舊程序輸入 `quit`，不要同時執行 `serve` 與 `bridge`。確認使用內建藍牙、單一螢幕，以及手邊可安全操作的 iPad；在互動式 PowerShell 啟動：

```powershell
.\artifacts\win-x64\KeyHop.Probe.exe bridge --confirm-built-in --enable-input
```

在 `>` 提示符執行 `receivers`、`authorize <正確編號>`、`status`，確認預期 iPad 已授權且為 `Ready`。配對及授權流程與下方第二階段相同；**授權、記住裝置或重新連線都不會自動接管**。

| 操作 | 行為 |
| --- | --- |
| `Ctrl+Alt+F9` | 在 Windows 時要求切至接收端；放開全部按鍵及滑鼠按鈕、再次檢查通道並送出中性報告後才啟用。等候「實體輸入目的地：裝置名稱」再開始輸入。在遠端時則返回 Windows。 |
| `Ctrl+Alt+F10` | 強制返回 Windows，也會取消尚未完成的切換；不依賴 iPad 游標位置、連線或通知回覆。 |
| `local` | 在主控台要求返回 Windows，再等待遠端放開報告結束。 |
| `status` | 分開顯示配對、訂閱、授權及目前實體輸入目的地；輸入 Hook 失效時提示重新啟動。 |
| `quit` / `Ctrl+C` | 先放行本機輸入，再結束報告工作、卸載 Hook 並停止廣播。遠端模式下先按強制返回，才能在主控台輸入 `quit` 或 Ctrl+C。 |

### 輸入與保護邊界

- 使用獨立的 Windows 低階鍵盤／滑鼠 Hook 執行緒；Hook 不等待藍牙、不輸出逐鍵內容。一般實體輸入只在遠端模式攔截，本機模式僅保留快捷鍵與原遠端按住鍵的放開尾端；通知只送往切換時鎖定的已授權接收端。
- 英文字母、數字、常用標點、方向鍵、功能鍵、數字鍵盤與左右修飾鍵有 HID 對應；先以 **英文／US 鍵盤配置**驗收。Windows 鍵傳為 HID GUI 修飾鍵，由 iPad 決定 Command 行為，不將 Ctrl 自動改為 Command。組字與輸入法由 iPad 處理，不傳送 Windows 輸入法的組字結果。超過六個非修飾鍵同時按住時回報 rollover，放開後恢復剩餘按鍵狀態。
- 滑鼠支援相對位移、左／右／中鍵、拖曳與垂直滾輪；小於一格的滾輪量會累積。遠端期間 Windows 游標停放在螢幕中央，返回時還原原位置；不鎖住游標範圍，不知道 iPad 的實際游標座標。
- 切換前要求所有按鍵與按鈕已放開，避免 Windows 留有按下狀態。返回時，原本送往遠端且仍按住的鍵／按鈕，其重複與放開事件不會重播給 Windows；新按鍵可立即在本機使用。
- 鍵盤與按鈕轉換依序傳送；只合併相鄰的純滑鼠移動，不跨過點擊、滾輪或鍵盤事件。佇列最多 128 個項目；積壓超過 500 ms、單次傳送超過 750 ms 或 Hook 訊息迴圈心跳失效時，停止接管而不是悄悄遺失按鍵放開。
- 失去通道／授權、斷線、鎖定、桌面切換、停止或錯誤時，先切回本機，再嘗試向**原接收端**送出全放開。突然斷線、強制結束程序或 Windows 異常時，不能保證 iPad 已收到放開。上述時間是保護門檻，不是實測延遲保證；Windows 低階 Hook 本身仍受系統排程與逾時規則限制。
- 不支援的實體鍵、額外滑鼠按鈕或水平滾輪會返回 Windows 並提示。軟體注入的事件不轉送；安全桌面、系統保留快捷鍵、觸控與手勢不承諾攔截或轉送。要執行 Windows 系統操作，請先強制返回。
- `authorize`、`forget`、`release` 與固定輸入測試會先返回本機，且操作完成前禁止再次接管，避免測試報告與實體輸入交錯。上一批傳送尚未結束時也不能重入或切換接收端。
- 只有明確啟動 `bridge --confirm-built-in --enable-input` 才安裝 Hook；拒絕重新導向主控台輸入／輸出及同一 Windows 工作階段的第二個橋接程序。不自動啟動、提升權限、改系統原則或保存鍵鼠內容。

### 第 3 階段切換後退回修正（2026-12-02）

- 操作者回報初版按 Ctrl+Alt+F9 後短暫切至 iPad，隨即顯示「輸入 Hook 失效」並返回 Windows，iPad 沒有滑鼠動作；第三階段實機驗收尚未通過。
- 移除滑鼠回呼中「另讀即時游標，只要與停放點不同就判定 Hook 失效」的路徑。事件座標與另一次讀取不是同一份時間快照，不能據此判斷 Hook 是否仍有效。位移改只依事件座標與停放點計算；保存、停放及還原游標明確使用實體座標 API，停放點的零位移不送出報告。
- 鍵鼠回呼與視窗訊息也會更新心跳，不再只依賴低優先權的計時訊息。500 ms 未回應保護、強制返回、傳送逾時與斷線交還仍保留；真正的訊息迴圈／快捷鍵錯誤會附上具體分類，不記錄游標座標或輸入內容。
- `verify-input` 新增合成滑鼠事件的回歸檢查：停放事件不轉送、正反向相對位移正確、返回後不攔截移動。直接呼叫正式的滑鼠事件處理方法，搭配記憶體傳送端，舊判定先重現失敗，修正後通過；不安裝 Hook、不移動真實游標、不傳送至 iPad。這不能取代下列實機複驗。
- 修正版程式碼基準：`6e5d931`。Release solution build 為 0 警告、0 錯誤；16 項接管／轉送相關測試、格式檢查及最終原生 EXE 的 `verify-input` 通過。原生說明已包含合成回歸；缺少輸入啟用參數及重新導向主控台的橋接仍以結束碼 2 拒絕。
- [目前的 Native AOT 發佈檔](./artifacts/win-x64/KeyHop.Probe.exe)：單一 Windows x64 EXE，5,433,856 bytes，PE 沒有 CLR header；SHA-256：`034D56DB3E93DA17E711E902343DF31270063B9EC7CADC2B3516C6C4445A3B60`。本次開發驗證沒有安裝實體 Hook、註冊快捷鍵、廣播或配對。

### 第 3 階段初版軟體驗證（2026-12-02，歷史紀錄）

- 程式碼基準：`9d3b339`。Release solution build 為 0 警告、0 錯誤；93 項硬體無關測試全數通過，格式與差異檢查通過。
- 當時的 Native AOT 發佈檔：單一 Windows x64 EXE，5,424,128 bytes，已檢查 PE 沒有 CLR header。
- 當時的 SHA-256（不適用於目前修正版）：`03FA2E7C530AC627B4C1E433599901A0CECC718CB0DBF36CB12F1E18FADA9FB0`。
- 從最終原生 EXE 執行 `--help`、`check`、`paired`、`verify-gatt`、`verify-input` 均成功；未確認的 `serve`、缺少 `--enable-input` 的 `bridge` 以及重新導向的橋接主控台均以結束碼 2 拒絕。
- 開發驗證沒有安裝實體輸入 Hook、註冊快捷鍵、移動游標、啟動廣播、配對或向 iPad 傳送輸入；沒有修改使用者的裝置記錄。下列實機驗收仍需有人操作 iPad，不能用這些軟體結果代替。

### 第 3 階段實機驗收

操作者已回報修正版可正常連線及移動滑鼠，並指出移動延遲明顯、順暢度不足。其他操作與復原項目仍按下表逐項複驗；軟體／合成測試不代替實機結果：

| 測試 | 應觀察的結果 |
| --- | --- |
| 未授權／缺通道 | 快捷鍵不能進入遠端，本機仍能操作。 |
| 實體文字與鍵盤 | 在兩端開啟可丟棄的文字區，切至 iPad 後測文字、方向鍵、Shift、Ctrl／Alt／Windows 鍵；Windows 不應同時收到同一份輸入。 |
| 滑鼠 | 移動、點擊、按住拖曳及雙向垂直捲動在 iPad 生效；Windows 不應同時操作其視窗。 |
| 正常／強制返回 | 分別用 Ctrl+Alt+F9 切回及 Ctrl+Alt+F10 強制返回；另測按住文字鍵或拖曳途中強制返回。Windows 可立即輸入，iPad 的按鍵／按鈕應放開。 |
| 斷線 | 遠端操作中，手動在 iPad 中斷連線；Windows 應恢復操作，不等待遠端放開成功。重連後不得自動接管。 |
| 停止與桌面保護 | 返回後 `quit`／Ctrl+C 可正常結束；鎖定／解鎖或安全桌面後不能自動恢復遠端控制。有失效提示時先重新啟動，不繼續使用舊的 Hook。 |

測試只使用可丟棄的內容與安全的點擊目標，不要錄製或提交實際輸入。完整的睡眠、重連與系統匣體驗仍屬第五階段。

### 第 3 階段輸入效能量測

- 每次實體接管只保留數字彙總：滑鼠事件數、合併數、成功送出的 HID 報告數、排隊延遲，以及報告傳送呼叫時間的平均、p95 上限與最大值。不保留鍵值、滑鼠座標或逐事件紀錄。
- 排隊時間從報告進入有界佇列至傳送工作取出；傳送時間涵蓋目標就緒檢查與 Windows GATT 通知 API 呼叫。**不等同 iPad 顯示指標的端到端延遲**；p95 是固定時間桶上限，非精確分位數。
- 讓橋接進入 iPad 後連續移動約 10–15 秒，停手，再用 Ctrl+Alt+F10 返回 Windows。返回與放開流程結束後會印出單行統計；可在相同操作下重測並回報該行。測試時不要輸入私人文字或記錄座標。
- 已先移除每次輸入都建立的捕捉型 enqueue 委派；未改變 HID 報告順序、移動合併、逾時／背壓或 local-first 交還規則。這項程式成本優化是否改善體感，仍待上述實機測量確認。
- 目前量測版程式碼基準：`d21aeae`。Release solution build 為 0 警告、0 錯誤；94 項硬體無關測試全數通過，格式檢查通過。原生 `verify-input` 通過；未啟用輸入的橋接與重新導向主控台均以結束碼 2 拒絕。
- [目前的 Native AOT 發佈檔](./artifacts/win-x64/KeyHop.Probe.exe)：單一 Windows x64 EXE，5,438,464 bytes，PE 沒有 CLR header；SHA-256：`BF2B7333958F7E6D58F3064A9B4DE9927FD7615A245F0ED006799A4801763BE2`。開發驗證沒有安裝實體 Hook、註冊快捷鍵、廣播或配對。

## 第 2 階段操作

| 目的 | 在 PowerShell 執行 | 判讀 |
| --- | --- | --- |
| 啟動前診斷 | `.\artifacts\win-x64\KeyHop.Probe.exe check` | 檢查介面數量、本機系統容器／擴充基座、LE 周邊角色、無線電及廣播原則。不自動修正系統設定。 |
| 配對但不知道是否連上 BLE | `.\artifacts\win-x64\KeyHop.Probe.exe paired` | 唯讀列出 Windows 已配對 BLE 裝置及已連線／未連線／未知；不建立 HID 服務。配對不等於訂閱或授權。 |
| 開始配對引導 | `.\artifacts\win-x64\KeyHop.Probe.exe serve --confirm-built-in` | 僅在確認只用內建藍牙、iPad 在手邊時執行。HID 廣播成功才顯示配對指引。 |
| 不啟動藍牙就移除記錄 | `.\artifacts\win-x64\KeyHop.Probe.exe forget` | 僅清除目前 Windows 使用者記住的接收端，不解除 Windows 配對，也不會撤銷其他程序的當次授權。 |

在 `serve` 的 `>` 提示符依序執行：

1. `receivers`：同時顯示 Windows BLE 配對／連線狀態、鍵盤及滑鼠各自的有效訂閱、本次授權與已記住的標記。只有有效的雙通道能接收輸入，不能單憑系統「已連線」判斷。
2. `authorize <編號>`：核對手上的 iPad，再按最近一次清單選擇。程式會重新查驗同一裝置，而不是以更新後清單的相同編號授權。未記住的同名裝置、已離開／更名、未配對或缺任一訂閱時，拒絕新授權。
3. `status`：查看就緒狀態、當次授權、已記住狀態、各接收端的配對／連線／通道，以及實體輸入目的地（第 2 階段始終為 Windows）。不重排前一次 `receivers` 的選取編號。`Ready` 仍需手動執行測試指令，不會接管輸入。
4. **選用** `remember`：只記住已授權且就緒的一臺裝置。下次只允許手動授權該裝置；要更換請先 `forget`。斷線、暫停或結束程序只清除當次授權。互動式 `forget` 會嘗試放開輸入、清除授權及已記住的記錄。

記錄位於個人 `%LOCALAPPDATA%\KeyHop\receiver.dat`（隨機鹽及裝置識別的 HMAC-SHA256 比對值），不含裝置名稱、原始藍牙位址、配對碼或按鍵。不會上傳；此記錄只用來辨識，不是憑證。讀取／儲存錯誤會提示，不把損壞資料當成首次使用。請不要分享個人設定檔或含裝置名稱的主控台輸出。

**診斷邊界：** 查閱本機 PolicyManager `current\device\Bluetooth` 的 [AllowAdvertising](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-bluetooth#allowadvertising)；`0` 時不啟動服務，缺值或 `1` 均不是廣播成功的證據。無權讀取或值無法辨識時中止。實際廣播仍以 Windows HID 狀態為準，只有明確的 `DisabledByPolicy` 等結果才歸因於相應原因。Windows 標示擴充基座時拒絕啟動；本機容器是識別線索，不保證硬體來源。容器不明時須人工核對，不能因只有一個介面或匯流排為 USB 就推論是內建。

**12/02 第二階段軟體驗證（歷史紀錄）：** 56 項無硬體測試通過（新增 12 項）；Release 建置、格式檢查及 Native AOT 發佈通過。當時的單一 EXE 為 5,204,480 bytes，SHA-256 `F9C5B7E4D0DFD020D7B2E478C82E7382F316A9D1EE0284DE93E77CDE55D7CC56`（不適用於目前第三階段發佈檔）。原生 `check`、`paired`、`verify-gatt` 均成功，未帶確認參數的 `serve` 仍以結束碼 2 拒絕。開發驗證沒有修改真實使用者的裝置記錄、啟動廣播或配對。

### 第 2 階段驗收（2026-12-02）

操作者在本版（`b6dbef5`）的實機驗收後回報：「我測試完了，看起來正常。」以此作為這組設備的第二階段驗收結果。未提供各指令的個別輸出，也未回報同名裝置或廣播遭原則停用的情境；這些不列為逐項實測通過。

**供日後複驗：** 用 `receivers` 與 `status` 核對 iPad，手動授權後執行 `remember`。`quit` 後重新啟動，預期仍辨識為「已記住」，但本次沒有授權；此時 `text` 應被拒絕。執行互動式 `forget` 後，預期記住標記與本次授權都消失，Windows 配對仍保留。

### 第 1 階段驗收（2026-12-02）

- **實機已明確回報：** Windows 與 iPad 顯示連線、iPad 收到固定字串 `KeyHop` 且游標有實際移動。
- **操作者驗收決定：** 在核對剩餘項目後，操作者表示「這邊應該都已經測試完了」，要求進入第二階段。以此作為此組設備的開發放行依據，不要求重做已完成的測試。
- **證據限制：** `click` 的畫面反應、放開有無卡鍵、滾輪各方向及是否調整 AssistiveTouch 未提供逐項結果；iPad 型號／iPadOS、轉接器與驅動版本也未提供。保留為「未記錄」，不補造測值或推定必要設定。
- **軟體基準：** 下列 11/27 收尾紀錄保留當時的 Native AOT 檔案雜湊、程式碼版本及 44 項測試結果。斷線復原、其他機型及乾淨 Windows 部署不在此次簽收範圍。

## 本階段收尾（2026-11-27）

操作者在更新執行檔後回報：

> 測試成功，可以透過這些指令進行文字輸入、鼠標移動等操作。

這是實體 iPad 的操作回報，不是以單元測試、配對或通知 API 成功代替接收端驗證。
本輪確立了指令式輸入的正向實機結果；下表分開記錄已知成果與仍需補齊的細節。

| 項目 | 收尾結果 |
| --- | --- |
| 程式碼基準 | `3922bdc`，包含廣播啟動修正、繁體中文訊息及可停住的相對位移測試 |
| iPad 文字 | 操作者先前已明確確認收到固定字串 `KeyHop`，本輪再次回報指令測試成功 |
| iPad 位移 | 操作者回報可操作滑鼠移動；舊小圈測試的返回動作已與指定相對位移測試分開 |
| 點擊、滾輪與放開 | 已納入測試流程；本輪成功回報未逐項列出結果，下次補記各項實際反應與是否卡鍵 |
| 硬體與設定 | iPad 型號／iPadOS、內建藍牙型號／驅動及 AssistiveTouch 變更前後結果尚未完整記錄 |
| 軟體回歸 | 44 項測試通過、0 失敗、0 略過；未啟動廣播或傳送輸入 |
| 發佈檔 | .NET 10 Native AOT、單一 EXE、4,790,272 bytes；先前已驗證 PE 沒有 CLR header |
| 程序與工作範圍 | 收尾檢查時沒有 Probe 在執行；未更改配對、未啟動廣播，也未開始第 2–6 階段 |

**當時統一使用 `artifacts\win-x64\KeyHop.Probe.exe`；此路徑持續用於目前階段的發佈。**
已確認原路徑是支援 `move <X> <Y>` 與 `wheel [刻度]` 的新版；
內容相同的 `artifacts\win-x64-mouse-test` 臨時副本已移除，避免版本混用。
本次只整理紀錄與副本，沒有重新建置或更換操作者測過的執行檔。

第 1 階段歷史版本 SHA-256（不適用於第 2 階段）：
`5323F0CDAE37E8FD31A434DFEBAA1EADC4E63A3E25CADB4F4A03470015EB8CC6`。
下方歷史章節的其他雜湊不適用於此檔案。

### 當時的接續點（已於 12/02 核對）

1. 先補齊第 1 階段驗收紀錄：點擊與按鈕放開、滾輪、指標設定，以及必要的非識別性硬體／系統資訊。
   保留本輪「測試成功」的操作者回報，不把尚未逐項記錄的結果補寫成已量測資料。
2. 核對原計畫的文字、位移、點擊及指標設定門檻後，再進入**第 2 階段：啟動檢查與配對引導**。
   重點是內建藍牙能力與廣播診斷、正確配對項目的指引，以及分開呈現已配對、已連線、
   已授權、輸入通道就緒與輸入目的地；不因本次成功就宣告所有系統原則或硬體組合均支援。
3. 睡眠、斷線／重連、鎖定、乾淨 Windows 電腦與其他 iPadOS 的驗證仍待後續階段完成。
   今晚不開發實體輸入接管、邊緣切換、系統匣或完整 UI。

重新測試時，使用上述統一路徑啟動 `serve --confirm-built-in`，
再依序 `receivers`、`authorize <正確編號>`、`status`；新程序不沿用前一次授權。
`quit` 會結束 Probe，不移除系統配對。

## 已實作

- 原生 Windows GATT HID 服務：6-key rollover 鍵盤、8 個修飾鍵、
  三鍵相對滑鼠、基本滾輪，以及鍵盤 LED 輸出報告。
- HOGP Battery Service；驗證工具固定回報 100%，**不是電腦的實際電量**。
  Battery 只發佈供已連線的接收端查詢，不另外要求廣播；發佈未確認時會顯示警告，
  但不阻擋第一階段鍵鼠驗證。
- 只讀藍牙能力檢查，以及不廣播的 GATT 建立檢查。
- 明確啟動後才廣播；由 Windows 與 iPad 的系統介面處理配對。
- 只有手動授權、已配對、且鍵盤與滑鼠都已訂閱的同一接收端，才能收到測試通知。
  不使用向所有訂閱者傳送通知的 API。
- 固定文字、移動、點擊與捲動測試；每次測試後嘗試送出全部放開。
- 可指定相對位移後停住，方便先將游標移離角落、對準安全目標，再測點擊與多格滾輪。
- 失去訂閱、連線或 HID 暫停時撤銷授權；授權只存在於此次程序記憶體。
- 明確啟用的實體鍵鼠橋接、切換／強制返回快捷鍵、帶有背壓保護的有序傳送及本機優先交還。

**`serve` 與唯讀診斷不攔截實體鍵鼠；只有 `bridge` 模式可在授權及快捷鍵確認後接管。**
目前沒有背景常駐、自動配對或自動重連。只在明確執行 `remember` 時儲存接收端辨識記錄。

主控台說明、狀態、警告與錯誤訊息使用**繁體中文**，輸出編碼為 UTF-8。
指令名稱保持英文；廣播與接收端狀態會附上原始識別名稱，例如
`已啟動（Started）`、`已就緒（Ready）`，方便比對診斷資料。
Windows 錯誤碼、HRESULT 與 ATT 錯誤碼也會保留。
可用 `--help` 查看指令及其中文用途；`text` 仍傳送固定字串 `KeyHop`，
不會因訊息中文化而改變 HID 測試內容、授權條件或啟動等待行為。

## 歷史驗證與修正

以下保留修正當時的結果與限制；最新狀態以頁首第三階段說明與驗收紀錄為準。

### 初版驗證結果

2026-11-27，程式碼版本 `1518774`，Windows `10.0.26300`、系統安裝的 SDK `10.0.400`：

| 檢查 | 結果 |
| --- | --- |
| Release 建置 | 通過，0 warnings / 0 errors |
| 單元測試 | 13 通過、0 失敗、0 略過 |
| SDK whitespace formatter | 通過 |
| NuGet 含間接相依套件稽核 | 當時套件來源未回報已知弱點 |
| Native AOT 發佈 | 通過；目錄只有一個 EXE，4,770,304 bytes |
| 原生檔案／執行檢查 | PE 沒有 CLR header；執行時顯示 `Native AOT: True` |
| 未明確同意的 `serve` | 拒絕執行，結束碼 2，不廣播 |
| 原生 `check` | 一個藍牙介面、支援 LE 與周邊角色、Radio 為 On |
| 原生 `verify-gatt` | 成功建立 HID / Battery 服務、特徵與報告描述元；結束碼 0 |
| 實際廣播、配對及 iPad 文字／指標／點擊 | **未測，不算通過** |
| 內建硬體身分、另一臺乾淨 Windows 電腦 | **尚待人工與實機確認** |

本次發佈檔 SHA-256：
`6900F3E9E958727D4D03BE0EE22FBDF63E16D07A82E3865CDB4AF1192652C90C`。
本次未啟動藍牙廣播、未配對、未改變 Radio 狀態，也未向接收端送出輸入。
GATT 建立成功不代表通知回呼或 iPad 相容性已經過實際連線測試。

### 廣播啟動修正

2026-11-27 的實機回報顯示，初版收到 `HID / Aborted / Success` 後立即結束。
這不是 iPad 不相容的證據，也不能僅據此判定系統原則或權限阻擋。
[BleHid 的啟動處理紀錄](https://github.com/abhishek-raj/windows-ble-hid/blob/bffb6f7b3a582006dfe1ddef049aac60fc61b84a/src/BleHid.Core/BleHidPeripheral.cs)
指出 Windows 在正常啟動途中可能先回報 `Aborted`，之後才回報 `Started`。

當時的修正版（`805ba03`）對 HID 與 Battery 分別追蹤啟動狀態；
目前 Battery 的門檻已依下節調整：

- 某個服務尚未成功啟動時，`Aborted / Success` 只會顯示等待訊息；
  **不是廣播成功，也不會開放配對指引或輸入操作**。
- 必須兩個服務都回報 `Started / Success` 才繼續，原本的 10 秒逾時不變。
- 有明確 Bluetooth 錯誤、停止或廣播資料不完整時立即失敗。
  某服務一旦成功啟動，再回報 `Aborted` 也立即失敗，不會重新當成啟動中。
- 10 秒內仍未啟動會列出兩個服務最後狀態並退出，不重試、不自動切換 Radio。

事件序列回歸測試已重現初版的過早失敗；修正後再驗證 `Aborted → Started`、
雙服務各自的啟動歷程、明確錯誤及啟動後中止。
這些是不接觸藍牙的軟體測試；修正版仍需人工重跑下列 `serve` 命令確認實際廣播，
不能把狀態測試通過當成已排除所有硬體／Windows 問題。
上面的初版檔案大小與 SHA-256 不適用於重新發佈的修正版。

本次修正驗證：20 項單元測試全數通過（含 7 項廣播狀態回歸案例）、
格式檢查通過、Native AOT 發佈成功，單一 EXE 的 `verify-gatt` 成功。
未執行廣播或配對。當時尚未中文化的修正版發佈檔 SHA-256：
`CFCAF9166F9B6CF6B209EF737A763DD5E1A87E5D928B3064B6F6B0002B92A1A6`。
此雜湊不適用於後續重新發佈的繁體中文版。

### 電量服務發佈修正

2026-11-27 的實機回報重複出現：`鍵鼠 HID：Started；電量 Battery：Created`，
10 秒後退出。程式當時要求兩個服務都為 `Started`，因此即使 HID 已啟動，
Battery 停在 `Created` 仍會使整體啟動逾時。**Windows 為何未啟動 Battery 尚未實測確認**；
不能僅憑此訊息判定是 iPad、硬體、原則或資源競爭問題。
舊版 Battery 設定為 `IsConnectable = true`、`IsDiscoverable = false`：

- [Microsoft BluetoothLE 官方範例](https://github.com/microsoft/Windows-universal-samples/blob/main/Samples/BluetoothLE/cs/Scenario3_ServerForeground.xaml.cs)
  說明 `IsDiscoverable` 決定遠端能否查詢此服務；`IsConnectable` 則會嘗試另外送出廣播請求。
  同一範例說明 `Aborted` 可能代表資源競爭。
- 依該範例，舊設定不符合「由 HID 提供可連線廣播、Battery 供連線後查詢」的用途。
  改正設定可避免額外要求可連線廣播，但仍須實測才能確認此機的 Battery 發佈結果。
- [BleHid](https://github.com/abhishek-raj/windows-ble-hid/blob/bffb6f7b3a582006dfe1ddef049aac60fc61b84a/src/BleHid.Core/BleHidPeripheral.cs)
  只對 HID 啟動廣播，上游宣稱 iPhone 可接收輸入；iPadOS 在上游仍未測。

修正版改為：

- 只有 HID 要求可連線廣播（`IsConnectable = true`、`IsDiscoverable = true`）。
- Battery 改為 `IsConnectable = false`、`IsDiscoverable = true`，只發佈供連線後查詢。
- 啟動門檻只要求 HID 回報 `Started`；HID 的 10 秒逾時、明確錯誤與啟動後中止仍立即失敗。
- Battery 發佈狀態會在 HID 啟動後最多再等 2 秒顯示，`status` 也會顯示；
  未確認或失效時只警告，不中止鍵鼠驗證。
  這項取捨尚未經 iPad 實測，iPad 是否要求 Battery 服務仍是驗收要記錄的項目。
- 這段等待結束後，再檢查 HID 的生命週期、Windows 當下狀態及錯誤／停止旗標。
  即使 HID 曾回報 `Started`，等待 Battery 期間失效也會退出，不顯示配對指引。

先前使用者回報「PC 與 iPad 顯示已連線」，是正向進展，但無法從現有紀錄判定
連線相對於程式逾時的時序；系統連線標示也不代表 HID 報告通道已就緒。
本修正只用非廣播的 `verify-gatt` 與單元測試驗證，實際廣播仍須人工重跑 `serve`。
首輪設定修正（`74d7668`）的驗證結果：建置 0 warnings、20 項單元測試通過、
格式檢查通過、Native AOT 發佈成功，原生 `verify-gatt` 結束碼 0。
當時發佈檔 4,777,984 bytes，SHA-256：
`4DA5EE238A8D33F7988D010AA0F901717E2527E113DBDDA1BD5B7057DF42809B`。
此雜湊不適用於後續加入 HID 等待後檢查的發佈檔。

啟動等待邏輯集中在可無硬體測試的 `AdvertisementStartup.WaitAsync`。
回歸案例涵蓋 HID 已啟動而 Battery 持續 `Created`、等待期間 HID 中止／停止／
資料不完整／明確錯誤、等待逾時時即時狀態失效、取消，以及 HID 本身未啟動的
10 秒逾時。沒有等待後檢查的版本已重現 5 個失敗案例。
修正後 28 項測試全部通過（含 8 項啟動等待案例），格式檢查及 Native AOT 發佈通過；
新版 `verify-gatt` 結束碼 0，未確認的 `serve` 結束碼 2，PE 的 CLR header RVA 為 0。
發佈目錄只有單一 EXE，4,781,056 bytes，SHA-256：
`30A8BE901A8BADAD002F6831AEA9C6E7E0A5D75E9F3B422455911AD0F9EEB732`。
**本次未執行廣播、配對或輸入測試；尚不能宣稱實機逾時已排除或 iPad 相容性通過。**
上述檔案大小及雜湊不適用於後續加入滑鼠定位測試的版本。

## 開發與發佈

建置環境：

- Windows x64；API 最低目標為 Windows 10 2004，但未宣稱所有 Windows 版本已實測。
- .NET SDK 10.0.400 或符合 [global.json](global.json) 的後續 .NET 10 SDK。
- Native AOT 需要 Visual Studio 的 **Desktop development with C++** 工具、
  MSVC x64/x86 編譯工具與 Windows SDK。

```powershell
dotnet --version
dotnet build .\KeyHop.slnx -c Release
dotnet test .\tests\KeyHop.Core.Tests\KeyHop.Core.Tests.csproj -c Release
dotnet publish .\src\KeyHop.Probe\KeyHop.Probe.csproj -c Release -r win-x64 -p:DebugType=None -p:DebugSymbols=false -o .\artifacts\win-x64
```

最後一個命令產生 Native AOT 執行檔；只需攜帶
`artifacts\win-x64\KeyHop.Probe.exe`，不需要在接收端安裝任何軟體。
尚待在未安裝開發工具的另一臺 Windows 電腦驗證發佈體驗。
不要額外設定 `PublishSingleFile`：Native AOT 本身已產生原生執行檔。
專案不複製原生 PDB 到發佈目錄；偵錯符號並非執行必要檔案。

SDK 10.0.400 預設選用的 AOT 編譯器 10.0.11 被 NuGet 稽核指出有已知弱點。
因此 [Probe 專案](src/KeyHop.Probe/KeyHop.Probe.csproj)明確選用
.NET 執行階段與 AOT 編譯器 10.0.15；沒有停用套件稽核或壓制警告。
Windows SDK projection 與 C#/WinRT 也使用明確版本，以驗證 trimming / AOT 相容性。

## 安全的本機檢查

```powershell
.\artifacts\win-x64\KeyHop.Probe.exe --help
.\artifacts\win-x64\KeyHop.Probe.exe check
.\artifacts\win-x64\KeyHop.Probe.exe verify-gatt
```

- 無參數或 `--help`：只顯示說明，不存取藍牙。
- `check`：檢查唯一藍牙介面、內建識別線索、LE、周邊角色、Radio 狀態與 Windows 廣播原則。
- `verify-gatt`：額外建立 HID 與 Battery GATT 服務及特徵，但**不廣播**、不配對、不傳送輸入。
- 錯誤、無法使用或逾時回傳非零結束碼；不自行打開藍牙、不更換驅動。

`IsPeripheralRoleSupported` 不足以證明硬體是內建藍牙。本階段要求操作者確認
沒有外接藍牙轉接器，並只接受 Windows 列出一個介面的環境。
即使 Windows 將介面歸在本機容器，仍須確認硬體；`--confirm-built-in` 不能覆寫已偵測到的阻擋。
能力檢查成功不代表可配對。

## 實體 iPad 驗證

請先確認使用自己的測試裝置、Windows 內建藍牙，以及可安全點擊的 iPad 畫面。
此流程會讓電腦可被附近裝置發現，不應在無人監看時執行。

```powershell
.\artifacts\win-x64\KeyHop.Probe.exe serve --confirm-built-in
```

1. 初始出現 `Aborted / Success` 與等待訊息時，讓程式繼續等待，最多 10 秒。
   確認鍵鼠（HID）的廣播狀態為 `Started`，且程式顯示配對指引，才繼續。
   記錄電量服務（Battery）是否顯示 `已發佈（Started）`；未確認發佈只會警告，不阻擋測試。
   若 HID 明確失敗或逾時退出，停止配對。可先關閉其他 BLE 周邊程式後重試，
   並提供 HID / Battery 完整狀態序列；不要因這個訊息就移除既有配對或更換驅動。
2. 在 iPad「設定 > 藍牙」尋找 Windows 電腦名稱，並處理兩端系統配對提示。
   名稱不一定是 KeyHop；只接受預期 iPad 的配對。不要錄製或提交配對 PIN。
3. 執行 `receivers`。列出已配對 BLE 裝置及 HID 訂閱者，不含只有傳統藍牙配對的項目。記錄是否已配對及兩個報告通道是否都已建立。
   若 iPad 已在舊版程式期間配對，可能仍沿用舊的 GATT 服務結構；
   重新連線後仍沒有訂閱者或只有一個通道時，再到兩端系統設定移除配對後重新配對，
   並記錄是否需要這個步驟。
4. 對照手上的 iPad，輸入 `authorize 1`（依實際編號）。
   有同名、身分不確定或多個未知裝置時，先在系統設定排除其他裝置，不要猜測。
   裝置名稱只用於人工辨識，通知的選擇使用此次訂閱的裝置識別。
5. `status` 必須顯示 `已就緒（Ready）`。只配對、只連線或只有一個通道都不算通過。
6. 在 iPad 開啟可丟棄的空白備忘錄，使用英文／US 實體鍵盤配置：
   - `text`：三秒後輸入固定的 `KeyHop`，不按 Enter。
   - `move`：三秒後依序向右、下、左、上各傳送 40 單位相對位移，每段間隔 1 秒。
     這是總位移量為 0 的小圈，不適合用來將游標移離角落；iPad 加速度與邊界也可能使終點不同。
   - `move 300 300`：三秒後分小步向右下相對移動，**不送反向返回位移、不點擊**。
     正 X 向右、正 Y 向下；可用 `move 20 0`、`move 0 20` 等微調到安全目標。
     各軸限 -2000 到 2000 的整數，不可同時為 0。
     數值不是像素或絕對座標，不能保證移到畫面中央，也不代表已知 iPad 上的游標位置。
   - `click`：三秒後在**目前游標位置**傳送一次左鍵按下與放開，不會移動游標。
     請先定位到無破壞性的目標，確認畫面確實回應點擊。
   - `wheel`：三秒後傳送 -1 刻度。可改用 `wheel -5`、`wheel 5` 分別測試兩個方向。
     刻度限 -20 到 20 的非零整數，每格間隔 150 ms。
     **游標本來就不會移動，應觀察游標下方的內容有沒有捲動**；方向取決於 iPad 捲動設定。
     先用手指開啟較長的內容並捲到中段，再用 `move <X> <Y>` 對準內容區，避免在邊界誤判。
7. 記錄 iPad 是否原本就顯示滑鼠指標。若需開啟
   「輔助使用 > 觸控 > AssistiveTouch」，分別記錄變更前後的結果，
   不把 iPhone 的上游經驗直接當作 iPad 必要設定。
8. `release` 嘗試釋放全部按鍵與滑鼠按鈕；`forget` 先嘗試釋放，再清除本次授權及已記住的接收端。
   `forget` 不移除 Windows 的系統配對；移除配對請用兩端的系統設定。
9. `quit`、Ctrl+C 或標準輸入結束會關閉服務。
   斷線、逾時或裝置暫停可能讓放開報告無法送達，工具會明確提示，
   不能因等待遠端而影響本機操作。

每次通知成功只代表 Windows API 回報成功，**不證明 iPad 已接收或採取動作**。
需要人工確認實際文字、游標移動及點擊三者。
重啟後若未重連，可先從 iPad 重新連線；仍無法使用時，在兩端移除舊配對再重新配對。
這是排查指引，不是已驗證的 iPad 重連保證。

### 游標看似停在左上角時

2026-11-27，使用者回報 `text` 可正確輸入 `KeyHop`，`move` 會短暫移動後回到左上角。
這與原版 `move` 在約一秒內走完四方向小圈的行為相符；
不能把「完成後回到附近」直接當成「完全沒有收到位移」。
當時已有文字與短暫位移的使用者回報，但其他測試尚未確認；後續成功回報見「本階段收尾」。

新版保留原小圈測試，但延長每段觀察時間，並增加上述指定相對位移及多格滾輪指令。
先單獨執行 `move 300 300` 並觀察全程，等游標停住後再進行微調、點擊或捲動。
放開報告的相對 X/Y 為 0，只表示沒有新位移，**不是將游標定位到左上角**。
若指定相對位移仍完全無效，或完成後仍跳回角落，先停止點擊／捲動測試，
記錄 `status`、鍵鼠通道狀態、測試期間非識別性錯誤，以及 AssistiveTouch 變更前後結果；
不要只憑 Windows 通知成功就宣告滑鼠可用。

更新執行檔前，先在舊的 Probe 終端機輸入 `quit` 或按 Ctrl+C，
看到 PowerShell 提示符後再啟動新版；新程序需重新 `receivers`、`authorize <編號>`。
若舊版仍執行而鎖住原本 EXE，先停止再更新，不要繼續用舊檔測試新指令；
可先用 `--help` 確認包含 `move <X> <Y>`。**不要同時執行多個 `serve`／`bridge`**。
這次沒有改變 HID 報告結構，不要求先刪除既有配對。

本次驗證：29 項相關測試通過（包含 16 項新增的位移／滾輪案例），格式檢查與
Native AOT 發佈通過。原生 `--help` 已列出新指令，未確認的 `serve` 仍以結束碼 2 拒絕；
發佈結果為單一 EXE，PE 沒有 CLR header。為避免干擾當時仍執行的舊 Probe，
本次發佈到 `artifacts\win-x64-mouse-test`，沒有啟動另一個 GATT 服務或向 iPad 傳送輸入。
這是當時的發佈紀錄；操作者後續已回報指令測試成功，收尾時亦已統一回原路徑。

### 第 1 階段驗收紀錄範本

本機記錄可命名為 `hardware-results.local.txt`（已被 Git 忽略）。
分享結果時只保留非識別性資訊：

| 項目 | 必填結果 |
| --- | --- |
| 發佈檔 | Git commit、檔案 SHA-256、是否顯示 `Native AOT：是` |
| 控制端 | Windows 版本、電腦型號、內建藍牙型號與驅動版本；不填序號或位址 |
| 接收端 | iPad 型號、iPadOS 版本；不填個人裝置名稱或識別碼 |
| 純軟體條件 | 無外接轉接器、未更換驅動、接收端未安裝配套 App |
| 配對與通道 | 配對結果、鍵盤與滑鼠訂閱、手動授權後的狀態 |
| 服務啟動 | HID 是否持續 `Started`、Battery 是否確認發佈、是否不再出現原本的雙服務逾時 |
| 文字 | 實際收到的固定測試字串、配置、修飾鍵及是否有卡鍵 |
| 指標 | 設定變更前／後的指標可見性、四方向移動 |
| 點擊與捲動 | 點擊結果、按鈕放開、滾輪結果 |
| 停止與復原 | Ctrl+C、斷線、重新連線；本機始終可操作，不自動重新授權 |
| 結論 | 通過／失敗／未測；失敗時的非識別性錯誤 |

**此範本供後續實機記錄使用；本機組合的放行決定與未記錄事項見頁首 12/02 驗收。**
這份範本同時包含後續復原與部署驗證，不把本輪可行性結果擴大為完整產品相容性宣告。
若 iPad 不相容或 Native AOT 無法運作，依原計畫重新決定產品取捨，
不自行改用外接轉接器、其他必要接收端或不同發佈方式。

## 技術邊界

- 只支援 HID Report Protocol；未宣告 Boot Protocol，沒有未實作的 Protocol Mode。
- HID report ID 放在 Report Reference（0x2908），不是通知 payload 的第一個位元組。
- Windows 自動管理 CCCD。報告特徵與控制點要求加密；授權與雙通道就緒另行檢查。
- 不發布 Windows 保留的 DIS、GAP、GATT 或 Scan Parameters Service。
  Windows 是否提供符合 iPad 需求的 DIS，仍包含在實機相容性驗證內。
- 不記錄實際按鍵、滑鼠活動、藍牙位址、配對密碼或持久裝置識別。
  `receivers` 會在主控台顯示裝置名稱供人工選擇；請勿把含個人名稱的終端逐字紀錄提交到 Git。
- 建置與單元測試不啟動廣播、不執行配對、不安裝輸入 Hook，也不傳送任何輸入。
- `verify-input` 只驗證 x64 Win32 結構、隱藏視窗及訊息迴圈；不安裝 Hook、不註冊快捷鍵、不移動游標、不開啟藍牙。它不能取代實機攔截與交還驗收。

實作依據為 [Microsoft GATT Server API](https://learn.microsoft.com/windows/apps/develop/devices-sensors/gatt-server)
、[LowLevelKeyboardProc](https://learn.microsoft.com/windows/win32/winmsg/lowlevelkeyboardproc)、
[LowLevelMouseProc](https://learn.microsoft.com/windows/win32/winmsg/lowlevelmouseproc)
及 [Bluetooth HOGP 規格](https://www.bluetooth.com/wp-content/uploads/Files/Specification/HTML/HOGP_v1.0/out/en/index-en.html)；
參考專案與上游相容性紀錄見產品需求。此處的程式為獨立實作。
