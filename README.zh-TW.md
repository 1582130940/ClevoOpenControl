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
  [English](README.md) | [简体中文](README.zh-CN.md) | 繁體中文
</div>

> [!IMPORTANT]
> Clevo Open Control（簡稱 COC）是一個獨立的社群專案，與 Clevo、Insyde、Intel、NVIDIA 或任何筆記型電腦 OEM
> 廠商均無關聯，也未獲得其認可、贊助或授權。所有產品名稱、商標、驅動程式與二進位檔案均歸各自所有者所有，使用風險自負。

Clevo Open Control 是面向 Clevo 筆記型電腦的開源控制面板，使用 .NET 11 與 WPF UI 建置。它透過原版 Control Center
使用的 EC、ACPI 與 DCHU 介面控制硬體；依目前機型的偵測結果，無法使用的項目會隱藏、停用或僅供檢視。

## 截圖

以下預覽使用模擬裝置與讀數，實際可用的控制項依機型而異。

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
| <img src="docs/screenshots/theme.png" width="100%" alt="淺色佈景主題" /> | <img src="docs/screenshots/tray-zh-TW.png" width="48%" alt="系統匣選單" /> <img src="docs/screenshots/osd-zh-TW.png" width="48%" alt="OSD" /> |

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
- [贊賞](#贊賞)
- [授權](#授權)

## 安裝

> [!WARNING]
> **安裝前請先解除安裝原版 Clevo Control Center 與 Fn hotkeys and OSD。** 兩者與 COC 共用同一套 EC、ACPI 與 DCHU
> 介面，不能同時執行。原版解除安裝程式可能移除 AcpiBridge 或 DCHU 元件，COC 安裝時會自動檢查並修復。

1. 在 Windows「設定 → 應用程式」中解除安裝 **Control Center** 及其 UWP 元件，以及 **Fn hotkeys and OSD**，套件名稱為
   `CLEVOCO.FnhotkeysandOSD`。COC 會接手兩者的硬體控制與 Fn 快捷鍵功能。依提示重新啟動電腦；BIOS 與 `ClevoXxx`
   韌體工具可以保留。
2. 從 [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest) 下載最新安裝程式並執行。
   安裝程式檢查 `ACPI\CLV0001` 和 `ACPI\CLV0002`。偵測到任一裝置即可繼續；兩者都沒有或查詢失敗時，取消安裝並還原已複製的檔案。
   缺少 .NET 11 Desktop Runtime 時，安裝程式會從 Microsoft 官方
   下載並安裝；失敗時會提供官方下載連結，手動安裝後可重新執行安裝程式。
3. 安裝輔助程式僅處理偵測到的 ACPI 橋接裝置。缺少驅動程式時安裝，舊版更新，已正常繫結同版或更新版本時略過。
   只有 `ACPI\CLV0002` 需要 `CCDCHUService`。
   `CCDCHUService` 缺少時可能需要修復 AcpiBridge1。服務使用原廠驅動程式套件，COC 和 Probe 使用私有的 `DCHU\InsydeDCHU.dll`（支援 `SetDCHU_DataEx`）。
   Intel 和 AMD 17h–1Ah 系列處理器使用系統共用的 PawnIO 驅動程式。僅在確認缺少或版本較舊時，安裝輔助程式才執行完整的 `PawnIO_setup.exe`。
   裝置可用但版本記錄不可靠時沿用現有驅動程式。COC 從自己的 `PawnIO\` 目錄載入已簽署的模組，其他處理器使用 ACPI、EC 或 Windows 備援。
   若提示需要重新啟動，請重新啟動 Windows 後再次檢查驅動程式狀態。
4. 首次啟動會顯示使用須知，說明直接讀寫 ACPI、EC 與硬體設定的風險。若無法儲存確認結果，COC 會顯示錯誤並在初始化硬體前結束。
   啟動時會複核 ACPI 橋接裝置與機型資訊，偵測到硬體變更或裝置缺失時顯示提示。若元件仍有缺失，總覽頁會顯示警告，可在「設定 → 驅動與相依套件」
   中執行安裝輔助程式修復。

## 功能

- **總覽** — 顯示 CPU、GPU、主機板與電池、記憶體與硬碟遙測，以及效能模式、預設風扇規則、Windows 電源模式、顯示卡
  切換、內螢幕型號與顯示模式、Fn 與 Win 鎖、Caps/Num/Scroll 狀態和顯示與音訊控制。不支援的項目自動隱藏，系統匣選單與
  介面共用偵測到的效能模式清單。顯存頻率可切換顯示晶片頻率或等效頻率。Control Center 處理程序仍在執行或未能完成驗證時會顯示警告。
- **自適應版面** — 各頁面使用統一的自適應卡片版面，卡片保持自然高度，視窗變寬或最大化時自動增加欄數並利用橫向
  空間，不會把單張卡片拉成長條。總覽頁在預設寬度下維持原版面，最大化後顯示卡切換併入上方一列。
- **溫度** — 顯示處理器封裝溫度，Intel CPU 另提供各核心溫度與 PCH 溫度；此外顯示顯示卡核心與顯示記憶體溫度、Intel
  SMBus 平台的記憶體模組溫度和硬碟溫度。不支援的卡片與感測器會自動隱藏，無法讀取的感測器顯示 N/A。核心隨卡片寬度
  自動分欄，封裝溫度與數值欄對齊。主機板卡片在 PCH 溫度上方顯示韌體回報的主機板產品名稱，包括非空白的 OEM 預留文字。
  底部趨勢圖可切換最近 15 分鐘、1 小時或 3 小時。
- **顯示卡活動** — 各顯示卡模式下顯示卡切換卡片都會顯示 GPU 活動並提供顯示卡管理入口。視窗可依內顯或獨立顯示卡
  分別檢視正在使用對應顯示卡的應用程式（清單來自 Windows GPU Engine 計數器，有 NVIDIA 驅動時還會合併其處理程序
  清單）並關閉應用程式；在混合或動態模式下還可短暫重新啟動獨立顯示卡裝置，讓 Windows 將應用程式移到內顯、使獨立
  顯示卡進入低耗電狀態。系統殼層處理程序不會被關閉，裝置也不會被永久停用。電源狀態偵測與管理支援 NVIDIA、AMD
  與 Intel 顯示卡；重新啟動需要 Windows 10 2004 或更新版本、系統管理員權限、混合或動態模式，且沒有顯示器連接在
  獨立顯示卡上。應用程式清單可依需求重新整理，也可開啟每 8 秒自動重新整理（預設關閉）。
- **散熱控制** — 切換到「自訂」後，選擇已偵測的風扇編輯曲線，也可匯入或匯出 JSON。十點曲線依效能模式和風扇儲存。
  經典四點表為全域設定，只能編輯中間兩點，首尾由韌體決定。中間點佔空比允許 0–100%，主動控制輸出最低 20%。
  支援手動控制但沒有可寫入的韌體表時，軟體曲線僅在自訂模式開啟主動控制後執行。若風扇表讀取不完整，COC 會保留原曲線，
  在完整讀取前無法編輯或開啟主動控制。轉速補償、渦輪和寂靜模式取決於韌體支援。無法確認最大或 MAX-Q 模式時，可透過
  `0xC1` 要求全速，指令成功不代表實測轉速已達最大值。若提示無法交還韌體控制，請檢查風扇並在散熱頁重試自動模式。
  選擇風扇模式即送出要求。若只顯示儲存值，可以在下拉式清單中直接重新選擇同一項。
  開啟主動風扇控制或轉速補償會自動切換到「自訂」。主動控制開關反映目前是否正在執行。
  若韌體持續回報零模式位元，主動控制會嘗試執行軟體曲線，不寫入韌體表。
  只有各通道佔空比回報都相符時才顯示「軟體曲線執行中」。散熱頁依序顯示曲線、最多四個風扇的轉速與佔空比、功能選項。
  本機曲線缺少或無效時，在散熱頁選擇「從韌體讀取曲線」；僅支援軟體曲線時選擇「使用內建曲線」。確認後只修復列出的本機通道，
  不寫入風扇表，不啟動主動控制。請檢查曲線後再套用。
- **效能** — 即時功耗下方的「目前功耗限制」並列顯示三種來源：DCHU AppSettings 第 6 頁快取的 PL1、PL2 與 PL1 時間，18 號緩衝區回報的平台值，
  以及受支援的 Intel 處理器上 MSR `0x610` 和 `0x601` 的暫存器讀數。回報值不是 BIOS 預設值，驗證儲存值也無法確認暫存器變化或實際功耗。
  軟體允許 1–330 W，PL1 不得高於 PL2。PL1 時間直接輸入支援的秒數（如 `96`），留空沿用原值。停留在輸入框上可查看可用值，灰字不會寫入。
  PL2 時間與 PL4 峰值功耗（W）唯讀。NVIDIA 僅在驅動程式提供時顯示要求上限，可能與實際執行的上限不同。另提供功耗趨勢圖和支援的 Windows 處理器原則、HAGS 設定。
- **遙測來源** — CPU 頻率由 Windows PDH 計數器估算，未取得的樣本不當作零值。Intel CPU 的溫度、封裝功耗、電壓與即時限制
  透過簽署的 PawnIO `IntelMSR` 讀取；PCH 溫度
  使用 `IntelPCHThermal`，以 `IntelOOBMSM` PMT 作為備援；DDR5 記憶體溫度透過 PawnIO `SmbusI801` 讀取 SPD5118。
  在 AMD 17h–1Ah 系列 CPU 上，透過簽署的 PawnIO `AMDFamily17` 模組以唯讀方式讀取 Tctl/Tdie 溫度、封裝功耗與
  SVI2 電壓，不執行 SMU/PM 表寫入；其他 CPU 及不可用的 AMD 感測器備援到 ACPI 熱區或 EC 遙測封包，無法讀取的
  項目保持隱藏。硬碟溫度優先讀取原生 NVMe SMART。GPU 遙測優先直接讀取 NVIDIA 驅動的 `nvml.dll`，不可用時備援到 `nvidia-smi` 並相容舊
  驅動欄位，所有顯示卡都會備援到依介面卡 LUID 過濾的 Windows GPU 計數器。設定中開啟後，LibreHardwareMonitor
  僅作為備援補充這些介面未提供的 GPU 欄位（如顯示記憶體溫度）。NPU 使用率透過 Windows 的神經網路
  GPU Engine 計數器讀取，支援 Intel AI Boost 與 AMD NPU；驅動未提供計數器時隱藏該列。混合顯示卡處於 D3 休眠
  或停用時不喚醒顯示卡，暫停相關輪詢並在啟動探測時略過 NVIDIA 查詢，在總覽頁標註狀態；顯示卡名稱從 PnP 保留，喚醒後補全延遲的
  NVIDIA 能力。NVIDIA 顯存頻率會結合最大顯存頻率與匯流排寬度，從驅動提供的半資料速率換算為與 HWiNFO 一致的晶片
  頻率與等效頻率。取樣間隔可選 1、2、3、5 秒，預設 2 秒。
- **燈光** — 白背光僅調整亮度（0–2 或 0–5 檔）。舊式單區、三區 RGB 使用 DCHU 指令 103，必要時改用 `CLEVO_GET` WMI。
  現代 4–6 區鍵盤使用 44 號封包。單鍵 RGB 和燈條分別偵測 HID，獨立重設。RGB 鍵盤僅在快取的開關和時長均有效時顯示熄燈計時器；
  這些快取只作為相容性依據，不是計時器即時讀數。支援單鍵閃爍、按鍵波紋與淡入淡出。預覽遵循 Windows
  顯示動畫設定。內嵌取色器包含色域、色相條、16 色預設與 R/G/B/HEX 輸入，燈效不支援調色時，色盤仍顯示但無法操作。切回自訂時保留原配色。支援逐列
  填充/清除、全分區套色、燈條預設、顏色記憶與立即熄滅/恢復。預覽下方顯示目前設定摘要。
  燈條色盤持續顯示，僅在靜態模式下可選色。呼吸預覽會在每次變暗時切換到下一種顏色，循環顯示七種顏色。
- **其他** — 「其他」頁集中放置裝置的次要資訊，並取代原版 Fn hotkeys and OSD 的功能，支援 Fn 鎖、Win 鎖、
  Fn 與 Win 交換以及 Caps、Num、Scroll 狀態。頁面將韌體讀取結果（EC 版本與 Fn 鎖狀態）和目前裝置的韌體 Fn
  快捷鍵定義合併到同一面板；Fn 鍵無法重新對應。效能模式、觸控板、Fn 鎖與鍵盤背光使用應用程式 OSD，亮度、音量、
  靜音與飛航模式使用 Windows 原生 OSD。
- **顯示與音訊** — 藍光濾鏡預設關閉，提供亮度、音量與靜音控制。OSD 透明度可選 0–100%，預設 50%；顯示時長可選
  1–5 秒，預設 2 秒；OSD 定位到目前顯示器工作區，並在解析度或 DPI 變化後重新定位；所有提示都帶有置中圖示徽章。
- **電池** — 顯示電池圖示、容量詳情、最高顯示 100% 的健康度、依 Control Center BatteryUtility 閾值判定的狀態
  （健康、衰退、需更換）、損耗、循環次數，以及電池韌體提供的製造日期、製造商、裝置名稱、序號、唯一 ID 與化學類型，
  另顯示充放電功率、電壓與趨勢圖。充電保護使用 FlexiCharger 30/31 或已確認的舊式 119/118 通道。
  僅從 17 號緩衝區讀到的閾值只供檢視。變更和還原均在原通道驗證。若提示僅確認 FlexiCharger 已回到關閉狀態，
  不代表原閾值也已還原，請重新整理後檢查。
- **記憶體與 NPU** — 顯示插槽使用情形、記憶體類型與頻率，以及偵測到可用的運算加速器並能讀取時顯示 NPU 使用率。
- **系統資訊** — 點擊標題列型號徽章查看 BIOS、EC、序號、UUID、主機板與 ACPI 橋接資訊；Windows 版本名稱依目前
  介面語言顯示。
- **設定** — 採用緊湊的自適應卡片網格，介面支援簡體中文、繁體中文與英文，提供佈景主題切換、取樣間隔、顯存晶片頻率/等效頻率切換、獨立的螢幕
  顯示（OSD）卡片、啟動行為、關閉時最小化至系統匣、托盤懸停狀態提示、開機自動啟動工作、Control Center 隔離、獨立的設定匯入與 CC 清理、統一的
  驅動程式與相依套件狀態清單、自動檢查更新（預設開啟，每 24 小時檢查一次，可調整間隔；發現新版本時顯示非模態更新
  橫幅與系統匣提示，關閉自動檢查後仍可手動檢查並開啟發佈頁面）、日誌保留時間，以及驅動程式目錄和日誌目錄入口。
  「開啟驅動程式目錄」直接開啟 COC 隨附的 `drivers` 子目錄，而非 Windows 驅動程式存放區。
- **關於** — 顯示應用程式資訊、版本、開源倉庫、常見問題及 Issues、贊助與更新日誌入口，開發者卡片具 GitHub 頭像並
  每日更新資料，附開源聲明；贊助按鈕開啟可掃描的 QR Code 對話方塊。
- **安裝輔助程式** — 提供在地化介面，負責元件檢查、驅動程式安裝更新與修復。
- **系統匣選單** — 在系統匣圖示上按右鍵可切換效能模式、顯示視窗或結束程式。用 ↑/↓ 或 Home/End 移動，按 Enter 或空白鍵執行，
  按 Esc 關閉。無法讀取目前模式時不顯示勾選標記。
- **背景執行** — 視窗隱藏時暫停完整遙測，系統匣提示只讀取少量感測器。主動溫控或等待交還風扇控制時，COC 不降低處理程序優先順序，
  也不啟用 EcoQoS。遙測不上傳，更新檢查與關於頁只讀取 GitHub 公開資訊。

## 使用說明

- **開機自動啟動** — 每次安裝或升級只套用一次最終的勾選結果，之後可在設定頁變更。COC 會核對高權限登入工作的歸屬，操作失敗時提示。
- **儲存設定** — 儲存失敗時保留原設定，請檢查磁碟空間和寫入權限。若提示變更已生效但偏好未儲存，請先核對裝置目前的設定再重試。
- **主動溫控** — 每個受控插槽都需要獨立曲線。若經典表不包含已偵測到的 SYS 風扇，仍可編輯表內曲線，但無法開啟主動控制。
  獨顯全部休眠或停用時，GPU 風扇改用 CPU 溫度。若有獨顯休眠或停用，其他獨顯仍在運作或狀態不明，
  或者溫度資料過期，COC 會停止主動控制並嘗試將控制權交還韌體。
- **更新與喚醒** — 更新時僅在驗證還原工作後保留風扇手動控制。若新執行個體未能接管，還原工作會嘗試交還韌體；
  在此之前手動接管成功也會取消本次還原。喚醒時會檢查即時風扇模式，不會單憑快取的效能設定切換效能模式。
  只有首次安裝且沒有既有風扇選擇時才初始化為「自動」。更新與覆蓋安裝會保留風扇模式和曲線；若有待交接的主動控制，
  COC 會重新核對裝置、模式與風扇回報，再恢復軟體曲線。
  「已結束手動控制，已要求自動模式」表示 COC 不再手動控制風扇，不代表已讀到韌體的即時模式。
- **總覽與遙測** — 僅顯示目前機型支援且可讀取的指標，隱藏項目不佔空間。混合顯示卡處於 D3 休眠時不會為了讀取感測器
  而喚醒顯示卡，顯示卡卡片顯示「D3 休眠」，系統或應用程式正常喚醒後恢復。顯示卡切換需要重新啟動，操作前會先確認。內螢幕顯示卡片顯示
  可確認的內螢幕型號、解析度與重新整理頻率。內螢幕無法調整時僅供檢視；若只有慣用模式，會明確標示，不視為即時值。
  關閉視窗預設最小化至系統匣，可在設定中改為直接結束；從系統匣還原時保留之前的普通或最大化狀態。
- **處理器原則** — 依核心類型和供電方式調整目前 Windows 電源計畫的 EPP 與最高頻率，不寫入 MSR。未偵測到電池時，隱藏並保留電池值。
  實體核心數來自 Windows。只有一類核心時顯示為「處理器」，不分大小核。最高頻率是偵測到的睿頻上限，不是即時頻率。
  讀不到某類核心的上限時，隱藏該類的頻率設定，仍可使用支援的 EPP 設定。
  EPP 越低越偏向效能。頻率選 0 表示不限頻（若支援）。自動列出可用的核心類型；按下「套用」只儲存該項中修改過的值，
  各類核心的範圍和步進分別驗證，不會將大核的設定複製給小核。
  動態處理器狀態或核心解除停泊的交流電和電池設定不一致時，會顯示「混合」與兩組值。
  開關中間的短橫表示混合或自訂狀態，首次按下切換為開啟。動態處理器狀態會將目前計畫的兩種供電設定改為 5–100% 或 100–100%。
  核心解除停泊依所選核心類別變更所有計畫的兩種供電設定。開啟時，保持 100% 的邏輯處理器不進入停泊；關閉時下限為 0%，
  由 Windows 視需要停泊。支援區分類別的混合架構處理器會顯示獨立開關。原有中間值在操作前保持不變。
  COC 只記住已寫入並驗證成功的開關選擇。更新或覆蓋安裝後，在相同裝置和核心配置下，僅還原這些類別中發生變化的值。
  一般啟動與重新整理頁面不會強制覆寫 Windows 設定。
- **燈光與電池** — 取色器與設定摘要即時更新；立即熄滅會記住熄滅前的狀態，供恢復上次燈光使用。
  鍵盤與燈條分別判斷亮度，亮度為零時停用對應的「立即熄滅」按鈕。燈光編輯失敗時，COC 會嘗試還原
  受影響的快取欄位並重送原指令。快取驗證通過不代表實際燈效已還原，請查看裝置。藍光濾鏡透過顯示 Gamma
  校準實現，在顯示設定變更或系統喚醒後重新套用。缺少的電量與電壓不顯示為零，滿充容量不替代設計容量。
  即使無法計算健康百分比，也可依循環次數或使用年限提示更換。
- **趨勢圖** — 將游標停留在圖表上時顯示時間、曲線名稱與數值。在圖表上拖曳可框選時間範圍放大，點擊「重設縮放」按鈕或雙擊圖表
  恢復完整範圍。歷史資料依所選範圍儲存在本機，過期樣本自動清理，解除安裝時隨使用者資料刪除，不會上傳。應用程式重新啟動、
  最小化或睡眠恢復後若取樣中斷，只保留最新連續曲線。
- **硬體遷移** — COC 僅依已確認的能力調整設定。切換到經典四點表時，會保留各效能模式編輯過的十點曲線；
  切回十點表時還原原曲線。若修改了轉換後的四點曲線，變更只帶回原先選用的模式。暫時讀不到表或閾值時保留原設定。
  新設定與硬體識別資訊一併儲存。
- **驅動程式與解除安裝** — 總覽頁和設定頁會提示目前硬體缺少的元件。如需重新啟動，請重新啟動後再次執行安裝輔助程式。
  安裝輔助程式保留已驗證的目前驅動程式，僅要求 Windows 移除相同來源、版本較舊且未使用的套件。這無法阻止 Windows Update 日後再次提供驅動程式。
  不要與原版 Control Center 或 Fn hotkeys and OSD 同時執行。

## 相容性

Clevo Open Control 需要系統管理員權限：主程式、安裝助手與探測工具皆使用 `requireAdministrator` 資訊清單，並拒絕在
非提升權杖下執行。安裝需要偵測到 `ACPI\CLV0001` 或 `ACPI\CLV0002` 中的至少一個。僅憑裝置 ID 無法保證所有功能都能使用。
軟體面向 Clevo Insyde 機型及其 OEM 機型，涵蓋 Intel 與 AMD 平台。所有功能都會依 CPU 廠商、
顯示卡廠商、韌體旗標與系統原則進行能力判斷，Intel 專用感測器、NVIDIA 專用功耗控制及系統未提供的處理器設定會隱藏
而非報錯。Flexikey 巨集與超頻功能不實作。

部分功能依賴本機已安裝的驅動程式與 Windows 版本：Intel 遙測與 AMD 17h–1Ah CPU 遙測需要隨安裝程式提供的 PawnIO
驅動程式；NVIDIA 遙測使用驅動程式中的 `nvml.dll`（備援 `nvidia-smi`），功耗上限使用 `nvidia-smi`；AMD GPU 感測器依賴 AMD 顯示驅動程式；NPU
使用率需要 Windows 11 及提供 ComputeAccelerator 計數器的 NPU 驅動程式；HAGS 與顯示卡裝置重新啟動需要 Windows 10
2004 或更新版本。藍光濾鏡使用標準 Windows GDI Gamma 校準，對 Intel、AMD 與 NVIDIA 顯示卡通用。內建套件的授權、
驅動程式備援與各廠商差異見 [docs/PLATFORM.md](docs/PLATFORM.md)。

## 下載

[![下載](https://img.shields.io/badge/Download-Latest%20Installer-success?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl/releases/latest)

**建議始終使用最新版本。** 舊版本可能缺少硬體能力判斷修正、驅動程式相容更新與安全性修正，且不再提供支援。COC
預設會自動檢查 GitHub Releases（每 24 小時一次），可在「設定 → 更新」中調整間隔或立即手動檢查；關於頁面也提供手動
檢查與開啟發佈頁面的入口。

從 GitHub Releases 下載最新安裝程式。請先解除安裝原版 Control Center 與 Fn hotkeys and OSD，再執行安裝程式。安裝程式會在
安裝驅動程式前檢查 Clevo Insyde ACPI 橋接硬體。缺少 .NET 11 Desktop Runtime 時，安裝程式會從 Microsoft 官方下載並安裝，失敗時
提供官方下載連結；隨後呼叫安裝輔助程式完成元件檢查與驅動程式修復。正式安裝的版本將設定、趨勢歷史與日誌儲存在
`%LOCALAPPDATA%\ClevoOpenControl`，本機編譯執行則儲存在可執行檔旁；覆蓋安裝會保留正式安裝的資料，解除安裝時一併移除。

## 編譯

編譯工具以可攜方式放在工作目錄的 `.tools\` 中，不向系統安裝編譯環境。驅動程式套件已包含在 `drivers\` 目錄中。

```text
ClevoOpenControl.slnx         解決方案
ClevoOpenControl.Core\        模型、硬體協定、遙測與系統服務
ClevoOpenControl.UI\          共用樣式、控制項、OSD、系統匣與組合服務
ClevoOpenControl.Views\       功能頁面與對話方塊
ClevoOpenControl\             應用程式入口與主視窗
ClevoOpenControl.SetupHelper\ 在地化安裝輔助程式
ClevoOpenControl.Probe\       唯讀能力與遙測探測工具（需要系統管理員權限）
ClevoOpenControl.Tests\       離線回歸測試（不隨應用程式安裝）
native\                       Rust 工作區（可移植核心邏輯，產生 coc_native.dll）
drivers\                      PawnIO、AcpiBridge 套件與 DCHU 檔案
installer\                    FluentSetup 專案
scripts\                      環境與建置腳本
```

在專案根目錄執行：

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

腳本會將可攜版 .NET 11 SDK、Rust 工具鏈和 FluentSetup CLI 下載到 `.tools\`，編譯原生核心、主程式並產生安裝程式。
已有工具鏈時，只需重建安裝程式：

```powershell
.\scripts\build.ps1 -Installer
```

執行離線回歸測試（含離屏 WPF 控制項），無須啟動主程式：

```powershell
.\.tools\dotnet\dotnet.exe build ClevoOpenControl.slnx -c Release
.\.tools\dotnet\dotnet.exe .\ClevoOpenControl.Tests\bin\Release\net11.0-windows\ClevoOpenControl.Tests.dll
```

本機預覽使用 `scripts\build.ps1` 產生的 `publish\app` 目錄；僅編譯解決方案不會產生該發佈目錄：

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

安全模式使用模擬裝置與記憶體中的暫存設定，不讀取日常設定，也不載入 DCHU。以上指令的預覽日誌位於
`publish\app\data\preview\logs`；安裝版的預覽日誌位於 `%LOCALAPPDATA%\ClevoOpenControl\preview\logs`。
安全模式仍需系統管理員權限。請使用 Windows 10 1809+（LTSC/Enterprise）或 Windows 11 23H2+ x64，以及 Windows PowerShell 5.1 或 PowerShell 7。

## 翻譯

介面與安裝輔助程式共用 `ClevoOpenControl/Assets/Lang/` 下的語言資源，語言清單由 `languages.json` 宣告。資源格式、
在地化介面與新增語言的步驟請見 [docs/TRANSLATION.md](docs/TRANSLATION.md)。README 翻譯：
[English](README.md) · [简体中文](README.zh-CN.md) · [繁體中文](README.zh-TW.md)。

## 致謝

- **[Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** — 介面結構、卡片版面、
  導覽與狀態圓點樣式參考。
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** — 單鍵 120-LED 矩陣版面與協定參考。
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** — 舊款 DCHU 命令 103 鍵盤協定與
  鍵盤類型識別參考。
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** — DCHU 15 色燈效、風扇偏移與
  渦輪旗標參考。
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** — PK04(1)/0xC1 佔空比協定與風扇控制
  安全性研究參考。
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** — Clevo ACPI 與 WMI 介面參考。
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** — 混合顯示卡 D3 無喚醒偵測、取樣間隔與
  EcoQoS 思路參考。
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** — 核心解除停泊、HAGS 開關與藍光濾鏡恢復思路參考。
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — 可選的 GPU 感測器增強來源。
- **[THRM](https://github.com/TIANLI0/THRM)** — 趨勢圖互動與歷史記錄持久化策略參考。

完整的上游參考清單、歸屬時間線、Control Center 3.0 參考與 Rust 遷移規劃見 [docs/UPSTREAMS.md](docs/UPSTREAMS.md)、[docs/CC_REFERENCE.md](docs/CC_REFERENCE.md) 與 [docs/RUST_PLAN.md](docs/RUST_PLAN.md)。

## 第三方元件與二進位檔案聲明

完整授權文字見 [NOTICE.md](NOTICE.md)。

| 元件 | 版本 | 授權 | 用途 |
|---|---|---|---|
| [.NET SDK / .NET 11 Desktop Runtime](https://dotnet.microsoft.com/) | 11.0.101 / 11.0.x | MIT | 執行階段與編譯工具鏈 |
| [Rust](https://www.rust-lang.org/) | 1.100.1 | MIT / Apache-2.0 | 原生核心編譯工具鏈 |
| [WPF UI](https://github.com/lepoco/wpfui) | 4.3.0 | MIT | Fluent 控制項、佈景主題與對話方塊 |
| [NAudio.Wasapi](https://github.com/naudio/NAudio) | 3.4.0 | MIT | 音量與靜音控制 |
| [TaskScheduler](https://github.com/dahall/TaskScheduler) | 2.12.2 | MIT | 開機自動啟動工作 |
| [System.Management](https://learn.microsoft.com/dotnet/api/system.management) | 11.0.1 | MIT | WMI 查詢與備援 |
| [FluentSetup](https://github.com/TIANLI0/FluentSetup) | 1.6.1 | MIT | 安裝程式建置 |
| [PawnIO](https://github.com/namazso/PawnIO) | 2.2.0 | LGPL-2.1-or-later | Intel MSR/PCH/SMBus 與唯讀 AMD 17h–1Ah 遙測 |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | 可選 GPU 感測器增強 |
| [Fluent System Icons](https://github.com/microsoft/fluentui-system-icons) | — | MIT | WPF UI 圖示字型 |
| [Lucide](https://github.com/lucide-icons/lucide) | 1.94.0 | ISC / MIT | 向量線條圖示，包含源自 Feather 的圖示 |
| AcpiBridge、AcpiBridge1 與 DCHU 套件 | 1.0.0.9 / 7.0.67.0 | OEM | ACPI 橋接與 DCHU 元件 |

`drivers\AcpiBridge*`、`drivers\DCHU\InsydeDCHU.dll` 與 `drivers\PawnIO_setup.exe` 是原樣分發的廠商或上游
二進位檔案，著作權歸各自所有者所有，不屬於本專案的 GPL 授權範圍。本專案不主張對任何廠商二進位檔案、驅動程式、韌體或商標的
所有權。LibreHardwareMonitor 會載入已安裝顯示卡驅動程式提供的廠商函式庫（`nvapi64.dll`/`nvml.dll`、`atiadlxx.dll`、
`ControlLib.dll`），不隨軟體分發這些函式庫。詳見 [docs/PLATFORM.md](docs/PLATFORM.md)。

## 日誌與清理

正式安裝的版本將設定、趨勢歷史與日誌存放在 `%LOCALAPPDATA%\ClevoOpenControl`，包括 `settings.json`、
`trend-history.bin` 與 `logs\` 下的 `app.log`、`setup-helper.log`。本機原始碼或建置輸出目錄執行的程式不屬於安裝副本，
其 `data\` 與 `logs\` 保存在可執行檔旁，測試日誌不會與正式安裝的日誌混在一起。日誌只記錄啟動背景以及失敗或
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
- 解除安裝原版 Control Center 可能移除 AcpiBridge 或 DCHU 驅動程式元件，安裝輔助程式會在首次安裝、每次更新和手動執行時檢查內建的 DCHU 檔案並修復驅動程式。
- 顯示卡切換、驅動程式安裝與清理可能需要重新啟動，重新啟動前都會先確認。
- 顯示卡管理中的關閉應用程式和短暫重新啟動顯示卡裝置會導致佔用對應顯示卡的應用程式關閉，請先儲存工作。僅在沒有
  顯示器連接到獨立顯示卡的混合或動態模式下才允許重新啟動獨立顯示卡裝置。

## 贊賞

如果 Clevo Open Control 對你有幫助，歡迎掃描下方 QR Code 贊賞支持作者：

![贊賞 QR Code](ClevoOpenControl.Views/Assets/Donate/donate_qr.png)

問題回報與硬體能力資訊可透過 GitHub Issues 提交。

## 授權

本專案採用 GNU General Public License v3.0 或更高版本授權，詳見 [LICENSE](LICENSE) 與 [NOTICE.md](NOTICE.md)。
隨附的第三方二進位檔案仍適用其各自授權。
