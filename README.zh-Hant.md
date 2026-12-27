<div align="center">
  <img height="128" src="assets/logo.png" alt="Clevo Open Control 圖示">

  # Clevo Open Control

  [![最新版本](https://img.shields.io/github/v/release/1582130940/ClevoOpenControl?logo=github&logoColor=white&color=blue&label=version)](https://github.com/1582130940/ClevoOpenControl/releases/latest)
  [![更新日期](https://img.shields.io/github/release-date/1582130940/ClevoOpenControl?logo=github&label=updated)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![下載次數](https://img.shields.io/github/downloads/1582130940/ClevoOpenControl/total?color=brightgreen)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![授權](https://img.shields.io/github/license/1582130940/ClevoOpenControl?color=informational&logo=gnu&logoColor=white&label=license)](LICENSE)
  <br>
  [![平台](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D6?logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  [![目標框架](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
  [![架構](https://img.shields.io/badge/Arch-x64-informational?logo=intel&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  <br>
  [English](README.md) | [简体中文](README.zh-Hans.md) | 繁體中文
</div>

> [!IMPORTANT]
> Clevo Open Control（簡稱 COC）是一個獨立的社群專案，與 Clevo、Insyde、Intel、NVIDIA 或任何筆記型電腦 OEM
> 廠商均無關聯，也未獲得其認可、贊助或授權。所有產品名稱、商標、驅動程式與二進位檔案均歸各自所有者所有，使用風險自負。

Clevo Open Control 是一款適用於 Clevo 筆記型電腦的開源控制面板，使用 .NET 11 與 WinUI 3（Windows App SDK 2.7.2）建置。它使用與原版 Control Center
相同的 EC、ACPI 與 DCHU 介面控制硬體；依偵測到的硬體能力，無法使用的控制項會隱藏、停用或變為唯讀。

## 截圖

以下預覽使用安全模式下的模擬裝置與讀數，實際可用的控制項依機型而異。除語言特定的系統匣與 OSD 截圖外，其餘介面截圖均為各語言共用的簡體中文截圖。

| 總覽 | 散熱 |
| :---: | :---: |
| <img src="docs/screenshots/dashboard.png" width="100%" alt="總覽" /> | <img src="docs/screenshots/cooling.png" width="100%" alt="散熱" /> |
| **效能** | **燈光** |
| <img src="docs/screenshots/power.png" width="100%" alt="效能" /> | <img src="docs/screenshots/lighting.png" width="100%" alt="燈光" /> |
| **溫度** | **其他** |
| <img src="docs/screenshots/temperature.png" width="100%" alt="溫度" /> | <img src="docs/screenshots/misc.png" width="100%" alt="其他" /> |
| **電池** | **設定** |
| <img src="docs/screenshots/battery.png" width="100%" alt="電池" /> | <img src="docs/screenshots/settings.png" width="100%" alt="設定" /> |
| **淺色佈景主題** | **系統匣選單 · OSD** |
| <img src="docs/screenshots/theme.png" width="100%" alt="淺色佈景主題" /> | <img src="docs/screenshots/tray-zh-Hant.png" width="48%" alt="系統匣選單" /> <img src="docs/screenshots/osd-zh-Hant.png" width="48%" alt="OSD" /> |

## 目錄

- [截圖](#截圖)
- [安裝](#安裝)
- [功能](#功能)
- [使用說明](#使用說明)
- [相容性](#相容性)
- [下載](#下載)
- [編譯](#編譯)
- [翻譯](#翻譯)
- [致謝](#致謝)
- [第三方元件與二進位檔案聲明](#第三方元件與二進位檔案聲明)
- [日誌與清理](#日誌與清理)
- [注意事項](#注意事項)
- [贊助](#贊助)
- [授權](#授權)

## 安裝

> [!WARNING]
> **安裝前請先解除安裝原版 Clevo Control Center 與 Fn hotkeys and OSD。** 兩者與 COC 共用同一套 EC、ACPI 與 DCHU
> 介面，不能同時執行。原版解除安裝程式可能移除 AcpiBridge 或 DCHU 元件，COC 安裝時會自動檢查並修復。

1. 在 Windows「設定 → 應用程式」中解除安裝 **Control Center** 及其 UWP 元件，以及 **Fn hotkeys and OSD**，套件名稱為
   `CLEVOCO.FnhotkeysandOSD`。COC 會接手兩者的硬體控制與 Fn 快捷鍵功能。依提示重新啟動電腦；BIOS 與 `ClevoXxx`
   韌體工具可以保留。
2. 從 [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest) 下載最新安裝程式並執行。
   安裝程式需要至少偵測到 `ACPI\CLV0001` 或 `ACPI\CLV0002` 其中之一；在 DCHU 之前的 AMI/Insyde 機型上，也可能透過舊版 `CLEVO_GET` WMI 介面（`ACPI\PNP0C14\0_0`）辨識；沒有上述介面的更舊藍天機型，在沒有 ACPI 橋接裝置時會依藍天 PCI 子系統廠商 ID（`0x1558`）辨識。都未偵測到或裝置列舉失敗時，安裝會停止並還原已複製的檔案。
   安裝程式已內建 .NET 11 自包含執行階段，無需另外安裝 .NET。需要無人值守安裝時，可在系統管理員命令列執行安裝程式並加上 `/quiet` 或 `/silent`。
3. 安裝助手會為每個偵測到的 ACPI 橋接裝置安裝缺少的驅動程式，或更新較舊的驅動程式。已正常繫結且版本相同或更高時略過。
   只有 AcpiBridge1（`ACPI\CLV0002`）需要 `CCDCHUService`。該服務使用原廠驅動程式套件；COC 和 Probe 則使用各自的
   `DCHU\InsydeDCHU.dll`（支援 `SetDCHU_DataEx`）。舊版 `CLEVO_GET` 平台和更舊的舊 EC 平台會略過 AcpiBridge 與 DCHU 步驟，僅檢查並按需安裝 PawnIO。
   Intel 與 AMD 17h–1Ah 系列處理器共用同一個 PawnIO 驅動程式。僅在驅動程式缺少或確認版本較舊時，安裝助手才會執行完整的
   `PawnIO_setup.exe`。裝置可存取但版本記錄不可靠時會沿用現有驅動程式。COC 從自己的 `PawnIO\` 目錄載入已簽署的模組，
   其他處理器使用 ACPI、EC 或 Windows 備援。
   若提示需要重新啟動，請重新啟動 Windows 後再次檢查驅動程式狀態。
4. 首次啟動會顯示使用須知，說明直接寫入 ACPI、EC 與硬體的風險，確認後才會進入應用程式。若無法儲存確認結果，COC 會顯示錯誤並在初始化硬體前結束。
   啟動時會複核 ACPI 橋接裝置與機型資訊，偵測到硬體變更或 ACPI 裝置消失時顯示提示。若仍有元件缺失，總覽頁會顯示警告，可在「設定 → 驅動程式與必要元件」
   中執行安裝助手修復。

## 功能

- **總覽** — 顯示 CPU、GPU、主機板與電池、記憶體與硬碟遙測，以及效能模式、預設風扇規則、Windows 電源模式、顯示卡
  切換、內螢幕型號與顯示模式、Fn 與 Win 鎖、Caps/Num/Scroll 狀態和顯示與音訊控制。不支援的項目自動隱藏；未偵測到
  無線網卡時，飛航模式快速鍵與開關會被停用。系統匣選單與介面共用偵測到的效能模式清單。顯示記憶體頻率可切換顯示晶片
  頻率或等效頻率。Control Center 處理程序仍在執行或 COC 無法確認掃描結果時，總覽頁會顯示警告。
- **自適應版面** — 各頁面使用統一的自適應卡片版面，卡片保持自然高度，視窗變寬或最大化時自動增加欄數並利用橫向
  空間，不會把單張卡片拉成長條。總覽頁在預設寬度下維持緊湊版面，最大化後顯示卡切換併入上方一列。
- **溫度** — 顯示處理器封裝、最高核心與可讀的各核心溫度及 PCH 溫度，顯示卡核心、熱點與顯示記憶體溫度（如有），Intel
  SMBus 平台的記憶體模組溫度，以及 NVMe 的一個或兩個溫度感測器。不支援的卡片與 GPU 列會自動隱藏，無法讀取的感測器顯示 N/A。核心隨卡片寬度
  自動分欄，封裝溫度與數值欄對齊。主機板卡片在 PCH 溫度上方顯示韌體回報的主機板產品名稱，包括非空白的 OEM 預留文字。
  底部趨勢圖可切換最近 15 分鐘、1 小時或 3 小時。
- **顯示卡活動** — 各顯示卡模式下顯示卡切換卡片都會顯示 GPU 活動並提供顯示卡管理入口。視窗可依內顯或獨立顯示卡
  分別檢視正在使用對應顯示卡的應用程式（清單來自 Windows GPU Engine 計數器，有 NVIDIA 驅動時還會合併其處理程序
  清單）並關閉應用程式；在混合或動態模式下還可短暫重新啟動獨立顯示卡裝置，讓 Windows 將應用程式移到內顯、使獨立
  顯示卡進入低耗電狀態。系統殼層處理程序不會被關閉，裝置也不會被永久停用。電源狀態偵測與管理支援 NVIDIA、AMD
  與 Intel 顯示卡；重新啟動需要 Windows 10 2004 或更新版本、系統管理員權限、混合或動態模式，且沒有顯示器連接在
  獨立顯示卡上。應用程式清單可依需求重新整理，也可開啟每 8 秒自動重新整理（預設關閉）。
- **散熱控制** — 切換到「自訂」後，選擇已偵測的風扇編輯曲線，也可匯入或匯出 JSON。十點曲線依效能模式和風扇儲存。
  經典四點曲線為全域設定，只能編輯中間兩點，首尾兩點由韌體管理。四點曲線的佔空比範圍為 0–100%，但主動控制要求的佔空比不會低於 20%。
  支援手動控制但沒有可寫入的韌體表時，軟體曲線僅在自訂模式開啟主動控制後執行。若風扇表讀取不完整，COC 會保留原曲線，
  在完整讀取前無法編輯或開啟主動控制。轉速補償、渦輪、寂靜模式和一次性風扇除塵取決於韌體支援；
  除塵約執行 60 秒並恢復先前的風扇模式。無法確認最大或 MAX-Q 模式時，可透過
  `0xC1` 要求全速；指令傳送成功並不代表已實測到對應轉速。如果交還控制失敗，請檢查風扇並在散熱頁重試「自動」模式。
  選擇風扇模式後會立即送出要求。若某模式僅顯示為已儲存，請重新選擇該項目以重試。
  開啟主動風扇控制或轉速補償會自動切換到「自訂」。主動控制開關會顯示排程器是否正在執行。
  若韌體持續回報零模式位元，主動控制可以執行軟體曲線，而不寫入韌體表。
  應用程式啟動、裝置重新啟動和喚醒後，只要已儲存的自訂設定與控制器狀態仍然相符，軟體曲線會自動恢復接管。
  只有各通道佔空比回報都相符時才顯示「軟體曲線執行中」。散熱頁依序顯示曲線、最多四個風扇的轉速與佔空比、功能選項。
  本機曲線缺少或無效時，在散熱頁選擇「從韌體讀取曲線」；僅支援軟體曲線時選擇「使用內建曲線」。確認後只修復列出的本機通道，
  不寫入風扇表，不啟動主動控制。請檢查曲線後再套用。
- **效能** — 即時功耗顯示可用的 CPU 封裝、IA、GT、DRAM、GPU 與 12VHPWR 讀數，每列最多四個；總功耗使用 CPU 封裝 + GPU。「目前功耗限制」顯示在即時功耗下方，並列比較三種來源：DCHU AppSettings 第 6 頁快取的 PL1、PL2 與 PL1 時間；18 號緩衝區回報的是平台值，而非 BIOS 預設值；受支援的 Intel CPU 上 MSR `0x610` 和 `0x601` 顯示暫存器限制值。驗證已儲存的設定不能證明暫存器已變更或實際功耗已變化。
  COC 接受 1–330 W，且要求 PL1 ≤ PL2。PL1 時間以秒為單位輸入受支援的數值（例如 `96`），留空則保留已儲存的時間。將滑鼠懸停在輸入框上可查看可用值；灰字提示不會寫入。
  PL2 時間與以瓦特為單位的 PL4 峰值限制為唯讀。GPU 功耗上限卡片顯示目前生效上限、可寫入的最大上限與預設上限；僅在 NVIDIA 軟體要求與目前上限不同時才會顯示。驅動程式未提供可軟體寫入的功耗上限介面或範圍時，該卡片隱藏。
  可用時，Windows 設定包括 HAGS、處理器狀態範圍、EPP、最高頻率、核心休眠和 PCIe ASPM。
- **遙測來源** — CPU 頻率由 Windows PDH 計數器估算，未取得的樣本不當作零值。Intel CPU 的溫度、封裝/域功耗、電壓與即時限制
  透過簽署的 PawnIO `IntelMSR` 讀取（含 RAPL 封裝/IA/GT/DRAM 能量計數器）；PCH 溫度
  使用 `IntelPCHThermal`，以 `IntelOOBMSM` PMT 作為備援；DDR5 記憶體溫度透過 PawnIO `SmbusI801` 讀取 SPD5118。
  在 AMD 17h–1Ah 系列 CPU 上，透過簽署的 PawnIO `AMDFamily17` 模組以唯讀方式讀取 Tctl/Tdie 溫度、封裝功耗與
  SVI2 電壓，不執行 SMU/PM 表寫入；其他 CPU 及不可用的 AMD 感測器備援到 ACPI 熱區或 EC 遙測封包，無法讀取的
  項目保持隱藏。硬碟溫度優先讀取原生 NVMe SMART（包含回報時可用的第二個感測器）。GPU 遙測優先直接讀取 NVIDIA 驅動的 `nvml.dll`，不可用時備援到 `nvidia-smi` 並相容舊
  驅動欄位，所有顯示卡都會備援到依介面卡 LUID 過濾的 Windows GPU 計數器。LibreHardwareMonitor 僅在背景補充缺少的
  CPU、GPU、記憶體、主機板與硬碟欄位。NPU 使用率透過 Windows 的神經網路
  GPU Engine 計數器讀取，支援 Intel AI Boost 與 AMD NPU；驅動未提供計數器時隱藏該列。混合顯示卡處於 D3 休眠
  或停用時，不會為了輪詢或啟動探測而喚醒它，總覽頁會標註該狀態；其名稱從 PnP 保留，喚醒後會確認先前延遲的
  NVIDIA 能力。NVIDIA 顯示記憶體頻率會結合最大顯示記憶體頻率與匯流排寬度，從驅動提供的半資料速率換算為與 HWiNFO 一致的晶片
  頻率與等效頻率。取樣間隔可選 1、2、3、5 秒，預設 2 秒。
- **燈光** — 白背光僅調整亮度（0–2 或 0–5 檔）。舊式單區、三區 RGB 使用 DCHU 指令 103，必要時改用 `CLEVO_GET` WMI。
  現代 4–6 區鍵盤使用 44 號封包。單鍵 RGB 和燈條各自需要相符的 HID 裝置，並可分別重設。僅在快取的開關與時長均有效時，才會顯示 RGB 閒置計時器；
  這些快取只用於判斷相容性，並非計時器的即時讀數。支援單鍵閃爍、按鍵波紋與淡入淡出。預覽採用扁平化鍵帽與燈段樣式，在燈光頁可見且視窗活動時播放動態燈效；靜態燈效、燈光休眠或 Windows 關閉動畫時顯示靜態畫面，且預覽不會傳送 HID 命令。內嵌取色器提供顏色選擇區、色相條、16 色預設和 R/G/B/HEX 輸入；燈效不支援調色時，取色器仍顯示但無法操作。切回「自訂」時會恢復先前的顏色。支援逐列
  填充/清除、全部區域填色、四種燈條預設、各燈效的燈條顏色記憶，以及立即熄滅/恢復上次燈光。每個預覽下方都會顯示摘要，包括目前效果、亮度、速度以及顏色或分區數量。
  燈條調色盤持續顯示，僅「靜態」模式允許手動變更顏色。呼吸預覽在可見時播放七色明暗動畫，視窗不活動或燈光休眠時暫停，且不會週期性傳送 HID 命令。
- **其他** — 「其他」頁集中放置裝置的次要資訊，並取代原版 Fn hotkeys and OSD 的功能，支援 Fn 鎖、Win 鎖、
  Fn 與 Win 交換以及 Caps、Num、Scroll 狀態。頁面將韌體讀取結果（EC 版本與 Fn 鎖狀態）和目前裝置的韌體 Fn
  快捷鍵定義合併到同一面板；Fn 鍵無法重新對應。效能模式、風扇模式、觸控板、攝影機、Fn 鎖與鍵盤背光使用
  應用程式 OSD，亮度、音量、靜音與飛航模式使用 Windows 原生 OSD。
- **顯示與音訊** — 藍光濾鏡預設關閉，提供亮度、音量與靜音控制。OSD 透明度可選 0–100%，預設 50%；顯示時長可選
  1–5 秒，預設 2 秒；OSD 定位到目前顯示器工作區，並在解析度或 DPI 變化後重新定位；所有提示都帶有置中圖示徽章。
- **電池** — 顯示電池圖示、容量詳情、電池健康度（保留超過 100% 的真實讀數）、依 Control Center BatteryUtility 閾值判定的狀態
  （健康、衰退、需更換）、損耗、循環次數，以及電池韌體提供的製造日期、製造商、裝置名稱、序號、唯一 ID 與化學類型，
  另顯示充放電功率、電壓與趨勢圖。充電保護使用 FlexiCharger 30/31 或已確認的舊式 119/118 通道。
  僅從 17 號緩衝區讀到的閾值只供檢視。變更和還原均在原通道驗證。若提示僅確認 FlexiCharger 已回到關閉狀態，
  不代表原閾值也已還原，請重新整理後檢查。
- **記憶體與 NPU** — 顯示插槽使用情形、記憶體類型與頻率，以及偵測到可用的運算加速器並能讀取時顯示 NPU 使用率。
- **系統資訊** — 點擊標題列型號徽章查看 BIOS、EC/ME 韌體、序號、UUID、主機板與 ACPI 橋接資訊；點擊內螢幕型號可檢視
  EDID 詳細資訊（型號、尺寸、製造日期、解析度、像素密度、伽瑪值、DPMS 與輸入）。Windows 版本名稱依目前介面語言顯示。
- **設定** — 可選擇三種介面語言之一，並設定佈景主題、取樣間隔、顯示記憶體等效頻率、效率模式與 OSD 選項。可設定啟動行為、關閉時最小化至系統匣、系統匣狀態提示和開機自動啟動工作。
  Control Center 隔離、設定匯入與清理是彼此獨立的操作。驅動程式與必要元件卡片會顯示元件狀態；「開啟驅動程式目錄」開啟 COC 隨附的 `drivers` 目錄，
  而非 Windows 驅動程式存放區。更新檢查預設每 24 小時執行一次，發現新版本時會顯示非模態橫幅與系統匣通知。可以變更檢查間隔或關閉自動檢查，
  這不會停用「立即檢查」或「開啟發佈頁面」。還可以設定日誌保留時間並開啟日誌目錄。
- **關於** — 顯示應用程式資訊、版本、開源倉庫、常見問題及 Issues、贊助與更新日誌入口，開發者卡片具 GitHub 頭像並
  每日更新資料，附開源聲明；贊助按鈕開啟可掃描的 QR Code 對話方塊。
- **安裝助手** — 提供在地化介面，負責元件檢查、驅動程式安裝更新與修復。
- **系統匣選單** — 在系統匣圖示上按右鍵可切換效能模式、顯示視窗或結束程式。用 ↑/↓ 或 Home/End 移動，按 Enter 或空白鍵執行，
  按 Esc 關閉。無法讀取目前模式時不顯示勾選標記。
- **背景執行** — 視窗隱藏時暫停完整遙測，系統匣提示只讀取少量感測器。效率模式預設開啟，僅在 COC 隱藏或最小化時
  降低處理程序優先順序、啟用 EcoQoS 並以非阻塞方式回收閒置記憶體；視窗可見或主動溫控時維持正常排程。
  遙測不上傳，更新檢查與關於頁只讀取 GitHub 公開資訊。

## 使用說明

- **開機自動啟動** — 每次安裝或升級只套用一次最終的勾選結果，之後可在設定頁變更。COC 會核對高權限登入工作的歸屬，操作失敗時提示。
- **儲存設定** — 儲存失敗時保留原設定，請檢查磁碟空間和寫入權限。若提示變更已生效但偏好未儲存，請先核對裝置目前的設定再重試。
- **主動溫控** — 每個受控插槽都需要獨立曲線。若經典表不包含已偵測到的 SYS 風扇，仍可編輯表內曲線，但無法開啟主動控制。
  獨顯全部休眠或停用時，GPU 風扇改用 CPU 溫度。若有獨顯休眠或停用，其他獨顯仍在運作或狀態不明，
  或者溫度資料過期，COC 會停止主動控制並嘗試將控制權交還韌體。
- **更新與喚醒** — 只有在驗證還原工作後，COC 才會在更新後保留手動風扇控制。如果新執行個體啟動失敗，還原工作會嘗試交還控制權，
  除非之後有新的接管成功（包括手動接管）。只有沒有既有風扇選擇的全新設定才會初始化為「自動」；升級或修復會保留你的風扇選擇與曲線。
  軟體曲線會在應用程式啟動、裝置重新啟動和喚醒後重新驗證並自動恢復。喚醒時會檢查即時風扇模式，僅憑快取的效能設定無法觸發效能模式切換。
- **總覽與遙測** — 僅顯示目前機型支援且可讀取的指標，隱藏項目不佔空間。混合顯示卡處於 D3 休眠時不會為了讀取感測器
  而喚醒顯示卡，顯示卡卡片顯示「D3 休眠」，系統或應用程式正常喚醒後恢復。顯示卡切換需要重新啟動，操作前會先確認。內螢幕控制不可用時，內螢幕卡片仍會保留已確認的型號、解析度和重新整理頻率。若 Windows 僅回報慣用模式，COC 會明確標示，而不會將其視為即時讀數。
  關閉視窗預設最小化至系統匣，可在設定中改為直接結束；從系統匣還原時保留之前的普通或最大化狀態。
- **處理器原則** — 使用各核心類別的滑桿或數值輸入框，在目前的 Windows 電源計畫中分別設定接電與使用電池時的 EPP 和最高頻率。EPP 越低越偏向效能；
  若支援，0 MHz 表示不限制頻率。按下「套用」只儲存該區域中修改過的核心類別。各類核心各自保留獨立的值、限制與步進。不會寫入任何 MSR。
  未偵測到電池時，這些編輯器會保留隱藏的電池設定。只有一類核心時顯示為「處理器」。實體核心數來自 Windows。
  顯示的最高頻率是偵測到的渦輪上限，而非即時頻率；若無法得知上限，該類的頻率編輯器會隱藏，EPP 仍可能可用。
  如果動態處理器狀態或處理器核心不休眠在接電與使用電池時不同，**混合**會同時顯示兩個值。短橫表示混合或自訂設定，首次按下會選擇「開啟」。
  動態處理器狀態會將目前計畫的接電與電池設定設為 5–100% 或 100–100%。**處理器核心不休眠**會依所選核心類別，修改所有電源計畫中的兩種供電設定。
  開啟時保持 100% 的邏輯處理器不休眠；關閉時將下限設為 0%，讓 Windows 視需要休眠處理器。在受支援的混合架構 CPU 上，兩類核心擁有獨立的開關。
  原有的中間百分比會保留，直到你主動修改。COC 會分別記住每個已驗證的開關選擇。在相同硬體上，更新或修復後首次符合條件的啟動只會還原這些類別中被變更的值。
  一般啟動與頁面重新整理不會覆寫 Windows 設定。
- **燈光與電池** — 取色器與設定摘要即時更新；立即熄滅會記住熄滅前的狀態，供恢復上次燈光使用。
  鍵盤與燈條分別判斷亮度，亮度為零時停用對應的「立即熄滅」按鈕。燈光編輯失敗時，COC 會嘗試還原
  受影響的快取欄位並重送原指令。快取驗證通過不代表實際燈效已還原，請查看裝置。藍光濾鏡使用顯示 Gamma
  校準，並會在顯示設定、解析度或重新整理頻率變更以及系統喚醒後重新套用。缺失的電池讀數會顯示為無法使用，而不會顯示為零。設計容量與滿充容量讀數相互獨立。
  即使沒有健康百分比，循環次數或電池使用年限也可以作為更換提示的依據。
- **趨勢圖** — 將游標停留在圖表上時顯示時間、曲線名稱與數值。在圖表上拖曳可框選時間範圍放大，點擊「重設縮放」按鈕或雙擊圖表
  恢復完整範圍。歷史資料依所選範圍儲存在本機，過期樣本自動清理，解除安裝時隨使用者資料刪除，不會上傳。應用程式重新啟動、
  最小化或睡眠恢復後若取樣中斷，只保留最新連續曲線。
- **硬體遷移** — COC 僅依已確認的能力調整設定。切換到經典四點表時，會保留各效能模式編輯過的十點曲線；
  切回十點表時還原原曲線。若修改了轉換後的四點曲線，變更只帶回原先選用的模式。讀取缺失不會清除之前的閾值或風扇表。
  新設定與硬體識別資訊一併儲存。
- **驅動程式與解除安裝** — 總覽頁和設定頁會提示目前硬體缺少的元件。如需重新啟動，請重新啟動後再次執行安裝助手。
  安裝助手保留已驗證的目前驅動程式，僅要求 Windows 移除未使用且版本較舊的相符套件。這無法阻止 Windows Update 日後再次提供驅動程式。
  不要與原版 Control Center 或 Fn hotkeys and OSD 同時執行。

## 相容性

Clevo Open Control 需要系統管理員權限：主程式、安裝助手與探測工具皆使用 `requireAdministrator` 資訊清單，並拒絕在
非提升權杖下執行。安裝程式要求至少偵測到一個 Clevo Insyde ACPI 橋接器（`ACPI\CLV0001` 或 `ACPI\CLV0002`），
或在 DCHU 之前的 AMI/Insyde 機型上偵測到舊版 `CLEVO_GET` WMI 介面，或在沒有上述介面的更舊機型上偵測到藍天 PCI 子系統簽章（`0x1558`）。
即使裝置 ID 相符，也無法保證所有功能都能使用。能力探測會依 CPU 廠商、顯示卡廠商、韌體旗標與系統原則逐項判斷功能，
因此 Intel 專用感測器、NVIDIA 專用功耗控制及無法使用的處理器設定會隱藏，而不是報錯。Flexikey 巨集與超頻功能尚未實作。

舊版 `CLEVO_GET` WMI 平台支援效能模式、風扇遙測、風扇模式與四點曲線，以及舊式鍵盤燈光。
既沒有 DCHU 也沒有 `CLEVO_GET` 的更舊藍天機型使用簽章 PawnIO `LpcACPIEC` 讀取處理器/顯示卡溫度、
風扇遙測（最多三個風扇）與自動/最大風扇控制。依賴 DCHU 的功能在兩種舊平台上均保持隱藏。

> [!NOTE]
> 0.0.7.x 舊平台支援僅依協定參考和離線測試實作，尚未在實體舊款藍天機型上驗證；如遇到問題，請回報機型、韌體行為和日誌。

部分功能依賴本機已安裝的驅動程式與 Windows 版本：Intel 遙測與 AMD 17h–1Ah CPU 遙測需要隨安裝程式提供的 PawnIO
驅動程式；NVIDIA 遙測使用驅動程式中的 `nvml.dll`（備援 `nvidia-smi`），功耗上限優先透過 `nvml.dll` 探測與設定，`nvidia-smi` 用於讀取上限並作為備援；AMD GPU 感測器依賴 AMD 顯示驅動程式；NPU
使用率需要 Windows 11 及提供 ComputeAccelerator 計數器的 NPU 驅動程式；HAGS 與顯示卡裝置重新啟動需要 Windows 10
2004 或更新版本。藍光濾鏡使用標準 Windows GDI Gamma 校準，對 Intel、AMD 與 NVIDIA 顯示卡通用。內建套件的授權、
驅動程式備援與各廠商差異見 [docs/PLATFORM.md](docs/PLATFORM.md)。

## 下載

[![下載](https://img.shields.io/badge/Download-Latest%20Installer-success?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl/releases/latest)

**請始終使用最新版本。** 舊版本可能缺少硬體能力判斷修正、驅動程式相容更新與安全性修正，且不再提供支援。COC
預設會自動檢查 GitHub Releases（每 24 小時一次），可在「設定 → 更新」中調整間隔或立即手動檢查；關於頁面也提供手動
檢查與開啟發佈頁面的入口。

從 GitHub Releases 下載最新安裝程式。請先解除安裝原版 Control Center 與 Fn hotkeys and OSD，再執行安裝程式。安裝程式內建
.NET 11 自包含執行階段，會在安裝驅動程式前檢查 Clevo Insyde ACPI 橋接硬體，隨後呼叫安裝助手完成元件檢查與驅動程式修復。
正式安裝的版本將設定、趨勢歷史與日誌儲存在
`%LOCALAPPDATA%\ClevoOpenControl`，本機編譯執行則儲存在可執行檔旁；覆蓋安裝會保留正式安裝的資料並移除舊版遺留的程式檔案，解除安裝時會移除已安裝檔案、安裝標記以及 LocalAppData 中的資料。

## 編譯

編譯工具以可攜方式放在工作目錄的 `.tools\` 中，不向系統安裝編譯環境。驅動程式套件已包含在 `drivers\` 目錄中。

```text
ClevoOpenControl.slnx         解決方案
ClevoOpenControl.Core\        模型、硬體協定、遙測與系統服務
ClevoOpenControl.UI\          共用樣式、控制項、OSD、系統匣與合成服務
ClevoOpenControl.Views\       功能頁面與對話方塊
ClevoOpenControl\             應用程式入口與主視窗
ClevoOpenControl.SetupHelper\ 在地化安裝助手
ClevoOpenControl.Probe\       唯讀能力與遙測探測工具（需要系統管理員權限）
ClevoOpenControl.Tests\       離線回歸測試（不隨應用程式安裝）
native\                       Rust 工作區（可移植邏輯與 Win32 系統輔助，產生 coc_native.dll）
drivers\                      PawnIO、AcpiBridge 套件與 DCHU 檔案
installer\                    FluentSetup 專案
scripts\                      環境與建置腳本
```

在專案根目錄執行：

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

腳本會將可攜版 .NET 11 SDK、Rust 工具鏈、GNU binutils 和 FluentSetup CLI 下載到 `.tools\`，將鎖定版本的 Rust
套件拉取到可攜 cargo 快取，編譯原生核心、主程式並產生安裝程式。已有工具鏈時，只需重建安裝程式：

```powershell
.\scripts\build.ps1 -Installer
```

執行離線回歸測試，無須啟動主程式：

```powershell
.\.tools\dotnet\dotnet.exe build ClevoOpenControl.slnx -c Release
.\.tools\dotnet\dotnet.exe .\ClevoOpenControl.Tests\bin\Release\net11.0-windows\ClevoOpenControl.Tests.dll
```

本機預覽使用 `scripts\build.ps1` 產生的 `publish\app` 目錄；僅編譯解決方案不會產生該發佈目錄：

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

安全模式使用模擬裝置與記憶體中的暫存設定，不載入一般設定，也不載入 DCHU。以上指令的預覽日誌位於
`publish\app\data\preview\logs`；安裝版的預覽日誌位於 `%LOCALAPPDATA%\ClevoOpenControl\preview\logs`。
安全模式仍需系統管理員權限。請使用 Windows 10 1809+（LTSC/Enterprise）或 Windows 11 23H2+ x64，以及 Windows PowerShell 5.1 或 PowerShell 7。

## 翻譯

介面與安裝助手共用 `ClevoOpenControl/Assets/Lang/` 下的語言資源，語言清單由 `languages.json` 宣告。資源格式、
在地化介面與新增語言的步驟請見 [docs/TRANSLATION.md](docs/TRANSLATION.md)。README 翻譯：
[English](README.md) · [简体中文](README.zh-Hans.md) · [繁體中文](README.zh-Hant.md)。

## 致謝

- **[Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** — 介面結構、卡片版面、
  導覽與狀態圓點樣式參考。
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** — 單鍵 120-LED 矩陣版面與協定參考。
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** — 舊款 DCHU 命令 103 鍵盤協定與
  鍵盤類型識別參考。
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** — DCHU 15 色燈效、風扇轉速補償與
  渦輪旗標參考。
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** — PK04(1)/0xC1 佔空比協定與風扇控制
  安全性研究參考。
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** — Clevo ACPI 與 WMI 介面參考。
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** — GPU 的 D3 無喚醒偵測、取樣間隔與
  EcoQoS 思路參考。
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** — 處理器核心不休眠、HAGS 開關與藍光濾鏡重新套用思路參考。
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — CPU、GPU、記憶體、主機板與硬碟的備援感測器。
- **[Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)** — 統一 `VectorIcon` 渲染器（側邊欄、系統匣、標題列、卡片、OSD 與安裝助手）使用的官方單色 Regular 輪廓與填滿；彩色 SVG 資源透過微軟 `SvgImageSource` 原樣顯示。
- **[思源黑體 Source Han Sans](https://github.com/adobe-fonts/source-han-sans)** — 應用程式介面可變字型（2.005R 中國與台灣子集），依據 SIL Open Font License 1.1 原樣綑綁（© 2014–2025 Adobe）。
- **[THRM](https://github.com/TIANLI0/THRM)** — 趨勢圖互動與歷史記錄持久化策略參考。

完整的上游參考清單、歸屬時間線、Control Center 3.0 參考與 Rust 遷移規劃見 [docs/UPSTREAMS.md](docs/UPSTREAMS.md)、[docs/CC_REFERENCE.md](docs/CC_REFERENCE.md) 與 [docs/RUST_PLAN.md](docs/RUST_PLAN.md)。

## 第三方元件與二進位檔案聲明

完整授權文字見 [NOTICE.md](NOTICE.md)。

| 元件 | 版本 | 授權 | 用途 |
|---|---|---|---|
| [.NET SDK / .NET 11 Runtime](https://dotnet.microsoft.com/) | 11.0.101 / 11.0.x | MIT | 執行階段與編譯工具鏈 |
| [Rust](https://www.rust-lang.org/) | 1.100.1 | MIT / Apache-2.0 | 原生核心編譯工具鏈 |
| [GNU binutils](https://www.gnu.org/software/binutils/) | 2.47 | GPL-3.0-or-later | Rust GNU 目標的可攜組譯器與 dlltool |
| [windows-rs（windows-sys）](https://github.com/microsoft/windows-rs) | 0.101.0 | MIT / Apache-2.0 | 原生核心中的 Win32 處理序與系統繫結 |
| [Windows App SDK (WinUI)](https://learn.microsoft.com/windows/apps/windows-app-sdk/) | 2.7.2 | MIT | WinUI 3 控制項、視窗與佈景主題 |
| [NAudio.Wasapi](https://github.com/naudio/NAudio) | 3.4.0 | MIT | 音量與靜音控制 |
| [TaskScheduler](https://github.com/dahall/TaskScheduler) | 2.12.2 | MIT | 開機自動啟動工作 |
| [System.Management](https://learn.microsoft.com/dotnet/api/system.management) | 11.0.1 | MIT | WMI 查詢與備援 |
| [FluentSetup](https://github.com/TIANLI0/FluentSetup) | 1.6.1 | MIT | 安裝程式建置 |
| [PawnIO](https://github.com/namazso/PawnIO) | 2.2.0 | LGPL-2.1-or-later | Intel MSR/PCH/SMBus 與唯讀 AMD 17h–1Ah 遙測 |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | CPU/GPU/記憶體/主機板/硬碟備援感測器 |
| [Lucide](https://github.com/lucide-icons/lucide) | 1.94.0 | ISC / MIT | 保留的線條圖示（GPU、風扇、風） |
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) | — | MIT | 統一 `VectorIcon` 路徑表中的單色圖示輪廓與填滿 |
| [思源黑體 Source Han Sans](https://github.com/adobe-fonts/source-han-sans) | 2.005R | SIL OFL 1.1 | 應用程式介面可變字型（中國與台灣子集，原樣綑綁） |
| AcpiBridge、AcpiBridge1 與 DCHU 套件 | 1.0.0.9 / 7.0.67.0 | OEM | ACPI 橋接與 DCHU 元件 |

`drivers\AcpiBridge*`、`drivers\DCHU\InsydeDCHU.dll` 與 `drivers\PawnIO_setup.exe` 是原樣分發的廠商或上游
二進位檔案，著作權歸各自所有者所有，不屬於本專案的 GPL 授權範圍。本專案不主張對任何廠商二進位檔案、驅動程式、韌體或商標的
所有權。LibreHardwareMonitor 會載入已安裝顯示卡驅動程式提供的廠商函式庫（`nvapi64.dll`/`nvml.dll`、`atiadlxx.dll`、
`ControlLib.dll`），不隨軟體分發這些函式庫。詳見 [docs/PLATFORM.md](docs/PLATFORM.md)。

## 日誌與清理

正式安裝的版本將設定、趨勢歷史與日誌存放在 `%LOCALAPPDATA%\ClevoOpenControl`，包括 `settings.json`、
`trend-history.bin` 與 `logs\` 下的 `app.log`、`setup-helper.log`。本機原始碼或建置輸出目錄執行的程式不屬於安裝副本，
其 `data\` 與 `logs\` 保存在可執行檔旁，測試日誌不會與正式安裝的日誌混在一起。日誌會記錄啟動時的環境資訊，以及失敗或
未完整執行的操作；正常完成的例行操作不寫入日誌。相同訊息在 5 分鐘內只記錄一次；超過大小上限後自動輪替並保留
一個備份，過期日誌依設定中的保留時間清理，預設保留 3 天。設定頁的「開啟日誌目錄」可直接開啟目前日誌資料夾。

**設定 → 匯出診斷包**會將 `report.txt`、`capabilities.json`、`telemetry.json`、`settings.json` 和可用日誌儲存為本機 ZIP。
分享前請檢查序號、路徑等資訊。安全模式只匯出前三個檔案，使用模擬硬體與遙測資料，不附帶設定檔和日誌。

**Control Center 隔離**會核對執行檔路徑與已註冊的安裝目錄或 Windows 應用程式套件，不只看處理程序名稱或工作名稱。COC 會停止
已確認的處理程序並暫時停用其啟動項目。關閉隔離只還原 COC 已備份且仍可確認的啟動項目，不覆寫替換項目，也不重新啟動已停止的處理程序。
隔離關閉時，COC 會在正常啟動時重試未完成的還原；解除安裝 COC 前也會嘗試還原。

**匯入 CC 設定**僅在確認後將支援的設定匯入 COC，不會解除安裝程式。**清理 CC**不需要先匯入，也不受舊設定是否存在影響。
如需保留舊設定，請先匯入。確認清理後，COC 可為所有使用者解除安裝已確認的 Control Center 和 Fn 快速鍵元件，並永久移除相關資料。
沒有安裝登錄時，僅清理已確認目標套件不存在的失效 CC 捷徑，保留啟動項目備份、設定與歸屬存疑的項目。
不會清理 `CCDCHUService` 或驅動程式存放區。重新啟動 Windows 需另行確認。

## 注意事項

- EC 與 ACPI 韌體寫入、顯示卡控制和驅動程式變更可能導致筆記型電腦不穩定。請僅在自己擁有的硬體上使用應用程式提供的
  功能；風扇曲線、風扇偏移、功耗限制、顯示卡功耗上限、顯示卡切換、充電閾值與驅動程式更新風險自負。
- 請先解除安裝原版 Control Center 與 Fn hotkeys and OSD 再安裝 COC，不要同時執行。
- 解除安裝原版 Control Center 可能移除 AcpiBridge 或 DCHU 驅動程式元件，安裝助手會在首次安裝、每次更新和手動執行時檢查內建的 DCHU 檔案並修復驅動程式。
- 顯示卡切換、驅動程式安裝與清理可能需要重新啟動，重新啟動前都會先確認。
- 顯示卡管理中的關閉應用程式和短暫重新啟動顯示卡裝置會導致佔用對應顯示卡的應用程式關閉，請先儲存工作。僅在沒有
  顯示器連接到獨立顯示卡的混合或動態模式下才允許重新啟動獨立顯示卡裝置。

## 贊助

如果 Clevo Open Control 對你有幫助，歡迎掃描下方 QR Code 贊助支持作者：

![贊助 QR Code](ClevoOpenControl.Views/Assets/Donate/donate_qr.png)

問題回報與硬體能力資訊可透過 GitHub Issues 提交。

## 授權

本專案採用 GNU General Public License v3.0 或更高版本授權，詳見 [LICENSE](LICENSE) 與 [NOTICE.md](NOTICE.md)。
隨附的第三方二進位檔案仍適用其各自授權。
