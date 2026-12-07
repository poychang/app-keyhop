---
appName:
  en: KeyHop
  zh-TW: 鍵躍
startDate: 2026-11-24
lastModified: 2026-11-26
hasPlan: true
---

# App: KeyHop

## Idea Summary

KeyHop 以純軟體的方式，讓 Windows 電腦扮演標準的 Bluetooth LE 鍵盤與滑鼠：只使用電腦內建藍牙、不需外接裝置，用同一組實體鍵鼠控制另一臺支援 HID over GATT Profile（HOGP）的電腦或平板。使用者將游標推過螢幕邊緣（預設為左側），鍵鼠輸入便跟著切換；接收端使用系統內建的藍牙鍵鼠支援，不必安裝配套 App。此想法延伸自 [ipad-bridge](https://github.com/a1103688841/ipad-bridge)、[winuc](https://github.com/fuba/winuc) 與 [BleHid](https://github.com/abhishek-raj/windows-ble-hid)，不再把接收端限定為 iPad，但第一版必須支援 iPad，也不承諾所有有藍牙的裝置都能使用。BleHid 已只靠 Windows 內建藍牙實現同類橋接，是純軟體路線的主要依據；實際能否使用，仍取決於電腦內建藍牙是否支援所需角色，以及接收端的相容性。iPad 在純軟體路線下尚未有實測紀錄，是最先要驗證的前提。

---

## 整理後內容

### 核心想法

應用程式讓 Windows 控制端成為接收端眼中的藍牙鍵盤與滑鼠。共用的是接在 Windows 上的實體鍵鼠，輸入在本機與接收端之間切換；不是把兩臺電腦接成對等的遠端控制系統，也不會自動讓接收端自己的鍵鼠反過來控制 Windows。

| 面向 | 想法 |
|---|---|
| 目標使用者 | 同時使用 Windows 電腦與另一臺電腦或平板，希望共用一組鍵鼠的人 |
| 核心價值 | 以自然的游標移動切換裝置，減少切換注意力與操作中斷 |
| 控制端 | Windows 電腦執行 KeyHop，透過內建藍牙將其連接的鍵鼠輸入送往接收端，不需外接裝置 |
| 接收端 | 支援 BLE HID／HOGP 主機角色的裝置，以系統內建能力接收鍵盤與滑鼠輸入 |
| 使用方式 | Windows 常駐提供橋接；視窗與系統匣顯示配對、輸入目的地及偏好設定 |
| 產品定位 | 純軟體的鍵鼠橋接：控制端只用內建藍牙、接收端免裝 App，不依賴區域網路或雲端 |

### 為什麼不只限於 iPad

HOGP 是藍牙鍵鼠使用的標準，不是 iPad 專屬協定。但兩端需要的能力不同：接收端要能把 BLE 裝置當作鍵鼠，控制端則要能扮演那個鍵鼠周邊。能連藍牙耳機、能掃描 BLE，或兩臺電腦能完成配對，都不代表已具備所需角色。

| 接收端 | 目前可據以判斷的資訊 | 本想法的支援定位 |
|---|---|---|
| iPad | winuc 以 iPad 為目標，但使用專用轉接器路線；BleHid 的純軟體路線已在 iPhone 實測可用，iPadOS 則尚未測試 | 第一版必要支援的接收端；純軟體路線下須最先實測確認 |
| 另一臺 Windows 電腦 | Microsoft 文件列有系統內建的 Bluetooth LE HID 接收支援；BleHid 實測 Windows 11 可接收輸入，但配對時須選對項目，橋接程式重新啟動後也需重新配對 | 有系統支援與上游實測依據，列為相容性候選，不能取代 iPad；配對引導與重連體驗須特別處理 |
| 其他電腦或平板 | BleHid 實測 macOS 與 Android 16 可用，受測的 Android 11 與 Samsung 電視無法使用，Linux 尚未測試 | 不預先宣稱所有平台都相容；逐一確認後才列入正式支援 |

資料依據：[winuc 說明](https://github.com/fuba/winuc#requirements)、[BleHid 接收端相容性](https://github.com/abhishek-raj/windows-ble-hid/blob/bffb6f7b3a582006dfe1ddef049aac60fc61b84a/README.md#host-compatibility)、[Microsoft：HID 傳輸支援](https://learn.microsoft.com/windows-hardware/drivers/hid/hid-transports)。此處依據文件與上游專案的實測紀錄，本 Repository 均**未實測**。

### 使用體驗概念

1. 在 Windows 啟動 KeyHop，先確認內建藍牙支援所需的周邊角色，再依指引於接收端配對；不支援時直接告知此電腦無法使用 KeyHop，不進入配對流程。
2. 顯示接收裝置與連線狀態；完成配對不代表已能接收輸入，通道就緒前不接管本機鍵鼠。
3. 游標持續推向切換邊緣（預設為螢幕左側）後，輸入切換至接收端；以「推過去」的阻力概念避免碰到邊緣就誤切換。
4. 在接收端將游標往反方向推回，或使用明確的強制返回快捷方式，恢復 Windows 本機輸入。
5. 接收端斷線、橋接停止或發生錯誤時，解除本機輸入接管，提示使用者目前已回到 Windows。

```mermaid
stateDiagram-v2
    state "未就緒，輸入留在 Windows" as Unready
    state "已就緒，輸入留在 Windows" as Local
    state "推向切換邊緣" as Pushing
    state "輸入送往接收端" as Remote
    [*] --> Unready
    Unready --> Local : 已配對且輸入通道就緒
    Local --> Pushing : 游標持續推向設定邊緣
    Pushing --> Local : 放棄跨越
    Pushing --> Remote : 確認跨越意圖
    Local --> Remote : 手動切換
    Remote --> Local : 推回或強制返回
    Local --> Unready : 斷線或停止橋接
    Pushing --> Unready : 斷線或停止橋接
    Remote --> Unready : 斷線或停止橋接
```

### 概念架構與輸入邊界

```mermaid
flowchart LR
    Input["接在 Windows 上的實體鍵鼠"] --> Route{"目前控制哪一端？"}
    Route -->|本機| Local["正常操作 Windows"]
    Route -->|接收端已就緒| Peripheral["KeyHop＋Windows 內建藍牙<br/>純軟體，不需外接裝置"]
    Peripheral -->|標準 BLE HID 鍵鼠輸入| Receiver["一臺 HOGP 接收端<br/>iPad 或相容電腦／平板"]
    Receiver -.->|連線與輸入通道狀態| Peripheral
    Peripheral -.->|失去就緒狀態，解除接管| Local
```

遠端控制時，鍵鼠不應同時觸發 Windows 本機操作；返回、停止或失去連線時，本機操作能力優先恢復。正常切回前應讓接收端的按鍵與按鈕回到放開狀態；突然斷線時不能保證還能送出放開訊息，因此不能為了等接收端回覆而卡住本機。

標準鍵鼠輸入不會自動回報接收端的螢幕配置與實際游標座標。winuc 依送出的滑鼠位移與設定的接收端尺寸估算返回位置；這能提供推回體驗，但不是同步讀取遠端游標。接收端的加速度、多螢幕或自行操作游標都可能造成偏差，強制返回必須是獨立於估算的復原方式。

### 設計方向

| 面向 | 方向 |
|---|---|
| 輸入切換 | 邊緣推進是主要方式，預設從 Windows 螢幕左側推出，可在設定中改為上、下、左、右任一側，推回方向隨之對應；第一版以單一螢幕為前提，不處理多螢幕配置。快捷方式提供明確的手動切換與強制返回；不依賴遠端游標估算才能返回 |
| 鍵盤 | 支援常用文字輸入、方向鍵與修飾鍵；依接收端系統處理快捷鍵習慣，不把 iPad 的 Command 對應直接套用到所有電腦 |
| 滑鼠 | 支援指標移動、點擊、拖曳與基本捲動 |
| 連線狀態 | 區分未連線、已連線未就緒、可控制但輸入仍在本機、正在控制接收端；持續顯示目標裝置 |
| 回復與保護 | 斷線、停止橋接或發生錯誤時，避免輸入遺失或留在錯誤裝置 |
| 系統保留操作 | Windows 安全桌面或系統保留快捷鍵不承諾轉送；遇到需要本機操作的情境，清楚提示並避免使用者失去控制 |
| 介面風格 | 採用 Fluent 2 設計語言，呈現符合 Windows 使用習慣的現代化介面；具體 UI 技術留待實作時選擇 |

### 來源與定位

此想法參考了幾種不同方向的跨裝置輸入方案：

| 方向 | 帶來的啟發 |
|---|---|
| [winuc](https://github.com/fuba/winuc) | 標準 HOGP 鍵鼠、邊緣推進與推回、強制返回、連線就緒狀態、系統匣及設定精靈；其專用轉接器路線與本產品的純軟體定位不符，不採用 |
| [ipad-bridge](https://github.com/a1103688841/ipad-bridge) | 以電腦直接扮演藍牙鍵鼠，透過游標移動切換輸入目的地，是本想法的主要概念來源 |
| [BleHid（windows-ble-hid）](https://github.com/abhishek-raj/windows-ble-hid) | 只用 Windows 內建藍牙實作 HOGP，不需額外硬體，並公開接收端與藍牙硬體的實測結果，是純軟體路線的主要依據；以快捷鍵或甩動游標切換目標，沒有邊緣切換 |
| [MouseLink](https://github.com/tukitohosi/mouselink) | 以額外硬體處理電腦與 iPad 的橋接，提供不同的硬體取捨與游標定位思路 |

KeyHop 的定位是結合兩者的長處：沿用 BleHid 驗證過的純軟體藍牙路線，加上 winuc 式的螢幕邊緣切換體驗。本想法保留「接收端不必安裝 App」與「游標跨越邊界切換」的定位，但不等於 Apple Universal Control 的完整替代品。鍵鼠橋接不包含跨裝置檔案拖放、剪貼簿同步或螢幕分享，這些能力不能從 HOGP 連線直接推得。

### 純軟體路線的依據與限制

以下依據 BleHid 的 [README](https://github.com/abhishek-raj/windows-ble-hid/blob/bffb6f7b3a582006dfe1ddef049aac60fc61b84a/README.md) 與[開發紀錄](https://github.com/abhishek-raj/windows-ble-hid/blob/bffb6f7b3a582006dfe1ddef049aac60fc61b84a/DEVELOPMENT.md)，以及 winuc 的 [README](https://github.com/fuba/winuc/blob/27e4657c509f62c7cd8b9dd150fc8d4a9a2280a8/README.md)、[邊緣切換設計](https://github.com/fuba/winuc/blob/27e4657c509f62c7cd8b9dd150fc8d4a9a2280a8/winuc/edge.py)與[連線狀態處理](https://github.com/fuba/winuc/blob/27e4657c509f62c7cd8b9dd150fc8d4a9a2280a8/winuc/app.py)整理；查閱日期為 2026-11-26。下列量測都來自上游專案，本 Repository 未執行這些專案。

| 來源資訊 | 對本想法的影響 |
|---|---|
| Microsoft 明列 Device Information Service（DIS）等服務不能由應用程式自行發布；winuc 因此改用獨立藍牙協定堆疊接管專用 USB 轉接器，並需切換驅動。BleHid 則量測到，在受測的 Windows 版本上，系統本身已提供 DIS，應用程式只需發布 HID 服務；macOS、Android 16、Windows 11 與 iPhone 都能接收輸入。 | 「不能自行發布 DIS」不等於「無法以原生方式扮演鍵鼠」。KeyHop 採純軟體路線，只使用 Windows 內建藍牙；winuc 的專用轉接器與驅動切換路線與此定位不符，不採用。 |
| BleHid 說明電腦的藍牙必須支援 LE 周邊角色；受測的 ThinkPad、Surface 與 Intel 內建藍牙可用，一款通用 CSR 轉接器則不行。系統原則也可能停用藍牙廣播。 | 純軟體不代表每臺電腦都能用。KeyHop 啟動時要先確認內建藍牙支援所需角色，且未被系統原則停用；不支援時告知無法使用，而不是讓使用者到配對階段才失敗。 |
| BleHid 指出 Windows 對外以「電腦」身分出現，桌面應用程式無法改成鍵盤或滑鼠；受測的 Samsung 電視看不到這臺電腦，BleHid 推測是因為電視只列出鍵鼠裝置。Windows 接收端會看到同一臺電腦的兩個項目，選錯就會連到無法使用的傳統藍牙。 | 接收端配對清單的呈現不受 KeyHop 控制。配對引導要協助使用者選對項目；只接受鍵鼠身分的裝置不列入支援範圍。 |
| BleHid 記錄橋接程式重新啟動後，Android 需手動連線、Windows 接收端需重新配對，macOS 則會自動重連，因此建議讓同一個程式持續常駐。 | KeyHop 應常駐於系統匣，避免不必要地重新啟動藍牙服務；重新啟動後的復原步驟要依接收端提供清楚指引。 |
| winuc 以配對記憶支援重新連線，並區分連上裝置與能送出輸入；失去就緒狀態時解除本機輸入接管。 | 配對引導、連線復原與輸入目的地是不同的產品狀態；重連後應先確認通道可用，不因偵測到裝置就立即轉送輸入。 |
| winuc 的游標返回依賴估算，並提供強制返回快捷方式；其說明也指出安全桌面及系統保留操作的限制。 | 邊緣切換需有防誤觸與可靠的手動復原，不宣稱能精確追蹤任何接收端游標或攔截所有系統操作。 |

Windows 限制來源：[Microsoft：Bluetooth GATT Server 的受限服務](https://learn.microsoft.com/windows/apps/develop/devices-sensors/gatt-server#restricted-services)。這項限制解釋了 winuc 為何改走專用轉接器路線；BleHid 的量測則顯示，在已測試的接收端上，它並未阻止以原生方式提供 HOGP。

### 技術方向與產品原則

- **主要技術方向**：維持 .NET 10、Native AOT 單一可執行檔的目標，藍牙只使用 Windows 內建能力。BleHid 以 .NET 實作同類功能，顯示同一技術生態可行；但 Native AOT 單一執行檔能否完整使用 Windows 原生藍牙能力，仍待驗證。winuc 的 Python 與專用轉接器路線不採用。
- **純軟體原則**：只依靠電腦內建藍牙與 Windows 系統能力，不要求使用者加裝轉接器或其他硬體。內建藍牙不支援 LE 周邊角色時，告知使用者此電腦無法使用 KeyHop；不提供替代方案，也不把使用者自行加裝的轉接器列入支援與測試範圍。
- **介面方向**：採用 Fluent 2 設計語言，重視清楚的狀態呈現、易理解的配對流程、鍵盤可操作性，以及 Windows 的深淺色與強調色體驗。UI 框架與呈現方式留待開發時選擇。
- **隱私原則**：輸入只用於目前選定的裝置，不記錄按鍵內容，不需帳號或雲端服務。
- **安全原則**：明確提示輸入目前送往哪一臺裝置；只有預期且已配對的接收端能接收輸入。配對、記住裝置及移除授權要有清楚操作，不將上游方便配對的做法直接視為已滿足本產品的身分確認要求。
- **可靠性原則**：連線中斷、使用者停止橋接或應用程式遇到問題時，優先確保電腦端仍可正常操作。

### 第一版概念範圍

**希望包含**

- Windows 控制端與一臺接收端的基本鍵盤、滑鼠橋接；iPad 是必要支援的接收端，另一臺 Windows 電腦等其他裝置列為相容性候選，不預先承諾所有平台。
- 只使用電腦內建藍牙的純軟體方案，啟動時檢查內建藍牙是否支援所需角色；不支援時告知無法使用。
- 以螢幕邊緣切換，預設為左側，可在設定中改為左或右側（操作者於 2026-12-07 決定不提供上、下邊緣）；並提供快捷方式作為替代操作。
- 配對引導、連線狀態、基本偏好設定與清楚的停止操作。
- 斷線後回到電腦輸入，並能再次連線。
- Fluent 2 風格的 Windows 介面。
- 以 .NET 10、Native AOT 單一執行檔作為技術目標。

**暫不納入**

- 多臺接收裝置同時控制，以及接收端實體鍵鼠反向控制 Windows。
- 多螢幕配置；第一版以單一螢幕為前提。
- 剪貼簿、檔案傳輸與裝置間同步。
- iPhone、觸控手勢，以及超出基本鍵鼠操作的功能。
- 自動啟動與自動更新；是否納入後續版本再討論。

### 主要挑戰與待驗證假設

這些是影響想法能否成為可靠產品的問題。驗證順序與完成條件見[執行規劃](./app-keyhop.plan.md)，具體驗證方式留給實作階段決定。

| 主題 | 需要釐清的問題 |
|---|---|
| 內建藍牙能力 | 使用者電腦的內建藍牙是否支援 LE 周邊角色？上游實測顯示多數受測的內建藍牙可用，但無法事先保證；如何在啟動時可靠判斷，並說明不支援的原因？ |
| 接收端相容性 | iPad 是第一版必要條件，但純軟體路線下尚未有實測紀錄：iPad 能否同時辨識鍵盤與滑鼠，滑鼠指標是否需要額外設定才會出現？不能只以成功建立藍牙連線判斷支援。 |
| 輸入體驗 | 鍵盤配置、修飾鍵、輸入法、滑鼠速度、滾輪及按住按鈕時切換的行為是否自然？ |
| 游標切換 | 邊緣推進是否容易理解且不易誤觸？接收端加速度、螢幕配置或自行移動游標造成估算偏差時，如何可靠地返回 Windows？ |
| 連線與復原 | 睡眠、鎖定、暫時離線、藍牙關閉，或 KeyHop 重新啟動後，能否清楚告知狀態並安全復原？部分接收端在橋接程式重新啟動後需手動重連或重新配對。 |
| 發佈目標 | Windows 原生藍牙能力能否搭配 .NET 10 Native AOT 單一執行檔？ |
| 介面品質 | Fluent 2 風格能否兼顧無障礙、鍵盤操作、輸入法與不同顯示設定？ |

### 參考資料

- [winuc](https://github.com/fuba/winuc)：邊緣切換、推回與復原體驗；其專用 USB 轉接器路線不採用
- [BleHid（windows-ble-hid）](https://github.com/abhishek-raj/windows-ble-hid)：以 Windows 內建藍牙實作 HOGP 的純軟體路線，以及接收端、藍牙硬體相容性與重連問題的實測紀錄
- [Microsoft：HID Transport Overview](https://learn.microsoft.com/windows-hardware/drivers/hid/hid-transports)：Windows 接收 BLE HID 裝置的系統支援
- [Microsoft：Bluetooth GATT Server](https://learn.microsoft.com/windows/apps/develop/devices-sensors/gatt-server)：控制端原生服務發布能力與限制
- [ipad-bridge](https://github.com/a1103688841/ipad-bridge)：游標跨越邊界、以電腦作為 iPad 藍牙鍵鼠的概念來源
- [MouseLink](https://github.com/tukitohosi/mouselink)：以額外硬體橋接電腦與 iPad 的替代方向
- [Fluent 2](https://fluent2.microsoft.design/)：介面設計語言與設計原則
- [Fluent 2：Windows](https://fluent2.microsoft.design/components/windows)：Fluent 2 在 Windows 平台的設計指引
- [Windows 與藍牙裝置（Microsoft Learn）](https://learn.microsoft.com/windows/uwp/devices-sensors/bluetooth)：Windows 藍牙能力與應用情境的官方文件

---

## Open Questions / Pending Topics

**使用體驗**

- [ ] **返回電腦**：如何呈現強制返回操作與估算偏差？除了推回與快捷方式，是否需要其他明確的返回方式？
- [ ] **鍵盤習慣**：不同接收端的修飾鍵、快捷方式與輸入法切換，哪些應有預設對應，哪些交給使用者設定？
- [ ] **游標呈現**：切換至接收端時，Windows 上的游標應如何呈現，才不會造成困惑或干擾？

**產品範圍**

- [ ] **iPad 驗證失敗時**：iPad 是第一版必要條件，純軟體是產品定位；若實測 iPad 無法透過電腦內建藍牙接收輸入，兩者無法同時成立，屆時要調整哪一項？
- [ ] **支援範圍**：iPad 已定為第一版必要接收端。上游已實測 macOS、Android 16、Windows 11 與 iPhone 可接收輸入，除 iPad 外，第一版是否正式支援其他接收端？哪些 iPadOS 版本、鍵鼠配置與藍牙硬體列為支援，而非僅能配對？
- [ ] **發佈取捨**：如果 Windows 原生藍牙能力無法與 .NET 10 Native AOT 單一執行檔兼顧，優先保留哪一項？
- [ ] **後續功能**：多臺接收裝置間切換、剪貼簿、開機自動啟動與自動更新是否納入後續版本？
- [ ] **產品識別**：名稱已定為 KeyHop（鍵躍），取鍵鼠輸入「跳」到另一臺裝置之意，不綁定 Windows 以保留未來擴充彈性。GitHub 上已有數個同名小型專案（例如 [rsaz/keyhop](https://github.com/rsaz/keyhop) 為鍵盤操作工具，2026-11-26 查詢）；商標、網域與應用程式商店名稱尚未確認。圖示與授權尚未決定。
