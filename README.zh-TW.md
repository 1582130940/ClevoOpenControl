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
使用的 EC、ACPI 與 DCHU 介面控制硬體；所有功能都會先偵測目前機型是否支援，不支援的項目自動隱藏。

## 截圖

截圖由各語言 README 共用，僅在介面發生明顯可見變化時更新。

| 總覽 | 散熱 |
| :---: | :---: |
| <img src="docs/screenshots/dashboard.png" width="100%" alt="總覽" /> | <img src="docs/screenshots/cooling.png" width="100%" alt="散熱" /> |
| **效能** | **燈光** |
| <img src="docs/screenshots/power.png" width="100%" alt="效能" /> | <img src="docs/screenshots/lighting.png" width="100%" alt="燈光" /> |
| **溫度** | **Fn 快捷鍵** |
| <img src="docs/screenshots/temperature.png" width="100%" alt="溫度" /> | <img src="docs/screenshots/fn.png" width="100%" alt="Fn 快捷鍵" /> |
| **淺色佈景主題** | **OSD** |
| <img src="docs/screenshots/theme.png" width="100%" alt="淺色佈景主題" /> | <img src="docs/screenshots/osd.png" width="100%" alt="OSD" /> |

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
   安裝程式會根據驅動程式 INF 檢查 `ACPI\CLV0001` 與 `ACPI\CLV0002`，缺少任一裝置時會提示不支援並取消安裝，
   並還原已複製的檔案。其他機型或 Clevo AMI 機型暫不支援。缺少 .NET 11 Desktop Runtime 時，安裝程式會從 Microsoft 官方
   下載並安裝；失敗時會提供官方下載連結，手動安裝後可重新執行安裝程式。
3. 安裝輔助程式檢查必要元件，並從隨附的 `drivers\` 還原缺少項目：AcpiBridge 與 AcpiBridge1 驅動程式、裝置
   `ACPI\CLV0001` 與 `ACPI\CLV0002`、`CCDCHUService`、應用程式內建的 `InsydeDCHU.dll`，以及 PawnIO 與已簽署的模組
   `IntelMSR`、`IntelPCHThermal`、`IntelOOBMSM`、`SmbusI801`。依提示重新啟動 Windows。
4. 首次啟動會顯示使用須知，說明直接讀寫 ACPI、EC 與硬體設定的風險。確認後進入主介面；啟動時會複核 ACPI 橋接裝置
   與機型資訊，偵測到硬體變更或裝置缺失時顯示提示。若元件仍有缺失，總覽頁會顯示警告，可在「設定 → 驅動與相依套件」
   中執行安裝輔助程式修復。

## 功能

- **總覽** — 顯示 CPU、GPU、主機板與電池、記憶體與硬碟遙測，以及效能模式、預設風扇規則、Windows 電源模式、顯示卡切換、
  Fn 與 Win 鎖、Caps/Num/Scroll 狀態和顯示與音訊控制。不支援的項目自動隱藏，系統匣選單與介面共用韌體宣告的
  效能模式清單。偵測到 Control Center 處理程序仍在執行時顯示警告。
- **自適應版面** — 各頁面使用統一的自適應卡片版面，卡片保持自然高度，視窗變寬或最大化時自動增加欄數並利用橫向
  空間，不會把單張卡片拉成長條。總覽頁在預設寬度下維持原版面，最大化後顯示卡切換併入上方一列。
- **溫度** — 顯示處理器封裝與各核心溫度、顯示卡核心與顯示記憶體溫度、全部記憶體模組溫度、所有硬碟溫度與 PCH 溫度；
  無法讀取時顯示 N/A。核心隨卡片寬度自動分欄，封裝溫度與數值欄對齊。底部趨勢圖可切換最近 15 分鐘、1 小時或 3 小時。
- **散熱控制** — 依效能模式儲存風扇策略，支援寂靜模式、渦輪風扇、風扇轉速補償與低延遲主動控制，以及 10 點
  PCHIP 風扇曲線。EC 風扇表固定為 10 級，自訂曲線依效能模式與風扇分別儲存，僅在「自訂」模式下可編輯；
  「恢復預設」載入內建平滑範本，範圍為 35–90°C、20–100%。最大與 MAX-Q 模式在 EC 忽略模式位元時透過
  PK04(1)/0xC1 佔空比通道強制滿載，切回自動、結束或休眠恢復時還原韌體控制。
- **效能** — 顯示 MSR 0x610 與 RAPL 目前功耗限制、PL1 與 PL2 及時間視窗、即時 CPU 封裝功耗、GPU 功耗及兩者合計、
  Control Center 儲存值及 BIOS 預設值。可設定 PL1、PL2 與 PL1 時間，有效範圍為 1–330 W、1–128 秒；PL2 時間
  未由 DCHU 單獨儲存，顯示 N/A。提供 SpeedStep、Speed Shift EPP、NVIDIA 顯示卡功耗上限與 Dynamic Boost 餘量。
  「Windows 功能」卡片包含硬體加速 GPU 排程（HAGS）與處理器核心解除停泊，底部為功耗趨勢圖。
- **遙測來源** — CPU 溫度與封裝功耗透過簽署的 PawnIO `IntelMSR` 讀取；PCH 溫度使用 `IntelPCHThermal`，以
  `IntelOOBMSM` PMT 作為備援；硬碟溫度優先讀取原生 NVMe SMART；DDR5 記憶體溫度透過 PawnIO `SmbusI801` 讀取
  SPD5118。LibreHardwareMonitor 僅用於補充 GPU 顯示記憶體結溫等感測器。混合顯示卡處於 D3 休眠或停用時不喚醒顯示卡，
  暫停相關輪詢，並在總覽頁標註狀態。取樣間隔可選 1、2、3、5 秒，預設 2 秒。
- **燈光** — 支援單鍵 RGB、3 區、4 區與 6 區 RGB 以及舊款 DCHU 15 色鍵盤，必要時改以 `CLEVO_GET` WMI 作為備援。修改即時生效；
  單鍵 RGB 支援逐鍵閃爍，按鍵波紋與淡入淡出透過鍵盤鉤子驅動。預覽跟隨硬體並遵循 Windows 顯示動畫設定。
  內嵌取色器包含色域、色相條、16 色預設與 R/G/B/HEX 輸入；目前效果不支援自訂顏色時自動變灰。
  預覽下方顯示目前效果、亮度、速度與顏色或分區數的設定摘要。
- **Fn 快捷鍵** — 取代原版 Fn hotkeys and OSD 的功能，支援 Fn 鎖、Win 鎖、Fn 與 Win 交換以及 Caps、Num、Scroll
  狀態。Fn 頁面顯示韌體讀取的 EC 版本、Fn 鎖狀態和目前機型的快捷鍵定義；Fn 鍵無法重新對應。效能模式、觸控板、
  Fn 鎖與鍵盤背光使用應用程式 OSD，亮度、音量、靜音與飛航模式使用 Windows 原生 OSD。
- **顯示與音訊** — 藍光濾鏡預設關閉，提供亮度、音量與靜音控制。OSD 透明度預設 50%，顯示時長可選 1–5 秒並預設
  2 秒，所有提示都帶有置中圖示徽章。
- **電池** — 顯示電池圖示、容量詳情、充放電功率、電壓與充電模式，設定後會重新讀取確認；底部為電池與充放電功率趨勢圖。
- **記憶體與 NPU** — 顯示插槽使用情形、記憶體類型與頻率以及 Intel NPU 使用率。
- **系統資訊** — 點擊標題列型號徽章查看 BIOS、EC、序號、UUID、主機板與 ACPI 橋接資訊。
- **設定** — 介面支援簡體中文、繁體中文與英文，提供佈景主題切換、取樣間隔、獨立的螢幕顯示（OSD）卡片、啟動行為、
  關閉時最小化至系統匣、開機自動啟動工作、Control Center 隔離、匯入並清理舊設定、統一的驅動程式與相依套件狀態清單、
  日誌保留時間以及日誌目錄入口。
- **安裝輔助程式** — 提供在地化介面，負責元件檢查、驅動程式安裝更新與修復。
- **資源佔用** — 無常駐服務，也不上傳遙測。視窗隱藏或最小化時暫停遙測輪詢，啟用 Windows EcoQoS 並回收工作集；
  日誌自動輪替清理。

## 使用說明

- **總覽與遙測** — 僅顯示目前機型支援且可讀取的指標，隱藏項目不佔空間。混合顯示卡處於 D3 休眠時不會為了讀取感測器
  而喚醒顯示卡，顯示卡卡片顯示「D3 休眠」，系統或應用程式正常喚醒後恢復。顯示卡切換需要重新啟動，操作前會先確認。關閉視窗
  預設最小化至系統匣，可在設定中改為直接結束。
- **效能與溫度** — PL1、PL2 與 PL1 時間透過 DCHU 寫入；PL2 時間沒有獨立的 DCHU 欄位，顯示 N/A。MSR 0x610
  的即時值取決於韌體是否開放 RAPL 及 BIOS 鎖定狀態，無法使用或未設定的項目顯示 N/A。SpeedStep、EPP 與核心解除
  停泊只修改 Windows 電源計畫，不寫入 MSR；核心解除停泊僅修改交流供電，恢復值為 4%。EC 韌體在高溫下可能忽略過低的
  自訂風扇曲線，這是硬體保護，切回自動模式即可恢復預設策略。
- **燈光與電池** — 取色器與設定摘要即時更新。藍光濾鏡透過顯示 Gamma 校準實現，在顯示設定變更、解析度或更新率
  切換、系統喚醒後會自動重新套用。電池充電閾值僅在韌體支援時顯示。
- **趨勢圖** — 將游標停留在圖表上時顯示時間、曲線名稱與數值。在圖表上拖曳可框選時間範圍放大，點擊「重設縮放」按鈕或雙擊圖表
  恢復完整範圍。歷史資料依所選範圍儲存在本機，過期樣本自動清理，解除安裝時隨使用者資料刪除，不會上傳。應用程式重新啟動、
  最小化或睡眠恢復後若取樣中斷，只保留最新連續曲線。
- **驅動程式與解除安裝** — 安裝要求同時具備 `ACPI\CLV0001` 與 `ACPI\CLV0002`，不支援的機型會收到提示並取消安裝。
  首次安裝和每次更新都會執行安裝輔助程式，檢查並安裝 AcpiBridge、AcpiBridge1、`CCDCHUService`、DCHU 與 PawnIO。
  程式執行期間也會偵測元件狀態，缺失時在總覽頁和設定頁提示，可隨時執行安裝輔助程式修復。不要與原版 Control Center
  或 Fn hotkeys and OSD 同時執行。

## 相容性

Clevo Open Control 面向同時提供 `ACPI\CLV0001` 與 `ACPI\CLV0002` ACPI 橋接裝置的 Clevo Insyde 機型及其 OEM
機型，安裝程式會檢查這兩項並拒絕其他機型，包括 Clevo AMI 機型。頁面、開關、風扇模式、效能控制與燈光後端都由
能力偵測決定，無法確認的項目一律隱藏。Flexikey 巨集與超頻功能不實作。

## 下載

[![下載](https://img.shields.io/badge/Download-Latest%20Installer-success?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl/releases/latest)

從 GitHub Releases 下載最新安裝程式。請先解除安裝原版 Control Center 與 Fn hotkeys and OSD，再執行安裝程式。安裝程式會在
安裝驅動程式前檢查 Clevo Insyde ACPI 橋接硬體。缺少 .NET 11 Desktop Runtime 時，安裝程式會從 Microsoft 官方下載並安裝，失敗時
提供官方下載連結；隨後呼叫安裝輔助程式完成元件檢查與驅動程式修復。設定、趨勢歷史與日誌儲存在 `%LOCALAPPDATA%\ClevoOpenControl`，
覆蓋安裝會保留這些資料，解除安裝時一併移除。

## 編譯

編譯工具以可攜方式放在工作目錄的 `.tools\` 中，不向系統安裝編譯環境。驅動程式套件已包含在 `drivers\` 目錄中。

```text
ClevoOpenControl.slnx         解決方案
ClevoOpenControl.Core\        模型、硬體協定、遙測與系統服務
ClevoOpenControl.UI\          共用樣式、控制項、OSD、系統匣與組合服務
ClevoOpenControl.Views\       功能頁面與對話方塊
ClevoOpenControl\             應用程式入口與主視窗
ClevoOpenControl.SetupHelper\ 在地化安裝輔助程式
ClevoOpenControl.Probe\       唯讀能力與遙測探測工具
drivers\                      PawnIO、AcpiBridge 套件與 DCHU 檔案
installer\                    FluentSetup 專案
scripts\                      環境與建置腳本
```

在專案根目錄執行：

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

腳本會將可攜版 .NET 11 SDK 和 FluentSetup CLI 下載到 `.tools\`，編譯主程式並產生安裝程式。已有工具鏈時，只需
重建安裝程式：

```powershell
.\scripts\build.ps1 -Installer
```

本機預覽介面：

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

安全模式不載入硬體 DLL，也不寫入任何硬體或系統設定。執行環境要求 Windows 10 1809 或 Windows 11 x64，以及
PowerShell 5.1 或更高版本。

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
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — 補充 GPU 感測器來源。
- **[THRM](https://github.com/TIANLI0/THRM)** — 趨勢圖互動與歷史記錄持久化策略參考。

## 第三方元件與二進位檔案聲明

完整授權文字見 [NOTICE.md](NOTICE.md)。

| 元件 | 版本 | 授權 | 用途 |
|---|---|---|---|
| [.NET SDK / .NET 11 Desktop Runtime](https://dotnet.microsoft.com/) | 11.0.101 / 11.0.x | MIT | 執行階段與編譯工具鏈 |
| [WPF UI](https://github.com/lepoco/wpfui) | 4.3.0 | MIT | Fluent 控制項、佈景主題與對話方塊 |
| [NAudio.Wasapi](https://github.com/naudio/NAudio) | 22.0.0 | MIT | 音量與靜音控制 |
| [TaskScheduler](https://github.com/dahall/TaskScheduler) | 2.12.2 | MIT | 開機自動啟動工作 |
| [System.Management](https://learn.microsoft.com/dotnet/api/system.management) | 11.0.1 | MIT | WMI 查詢與備援 |
| [FluentSetup](https://github.com/TIANLI0/FluentSetup) | 1.6.1 | MIT | 安裝程式建置 |
| [PawnIO](https://github.com/namazso/PawnIO) | 2.2.0 | LGPL-2.1-or-later | MSR、PCH 與 SMBus 遙測 |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | 補充 GPU 感測器 |
| [Fluent System Icons](https://github.com/microsoft/fluentui-system-icons) | — | MIT | WPF UI 圖示字型 |
| AcpiBridge、AcpiBridge1 與 DCHU 套件 | 1.0.0.9 / 7.0.67.0 | OEM | ACPI 橋接與 DCHU 元件 |

`drivers\AcpiBridge*`、`drivers\DCHU\InsydeDCHU.dll` 與 `drivers\PawnIO_setup.exe` 是原樣分發的廠商或上游
二進位檔案，著作權歸各自所有者所有，不屬於本專案的 GPL 授權範圍。本專案不主張對任何廠商二進位檔案、驅動程式、韌體或商標的
所有權。

## 日誌與清理

設定、趨勢歷史與日誌統一存放在 `%LOCALAPPDATA%\ClevoOpenControl`，包括 `settings.json`、`trend-history.bin`
與 `logs\` 下的 `app.log`、`setup-helper.log`。日誌只在發生事件或錯誤時寫入，重複訊息會自動合併；超過大小上限後
自動輪替並保留一個備份，過期日誌依設定中的保留時間清理，預設保留 3 天。設定頁的「開啟日誌目錄」可直接開啟該資料夾。

「匯入並清理」優先呼叫 Control Center 與 Fn hotkeys and OSD 的解除安裝路徑，清除 UWP 與 MSI 套件、殘留服務、安裝目錄、
捷徑、啟動項及不支援的設定檔案，並保留驅動程式存放區中的 `CCDCHUService`。其他使用者設定檔、`WindowsApps` 與系統管理
的目錄不會被手動刪除。

## 注意事項

- EC、ACPI 與 MSR 寫入可能導致筆記型電腦不穩定。請僅在自己擁有的硬體上使用應用程式提供的功能；風扇曲線、風扇偏移、功耗
  限制、顯示卡功耗上限、顯示卡切換、充電閾值與驅動程式更新風險自負。
- 請先解除安裝原版 Control Center 與 Fn hotkeys and OSD 再安裝 COC，不要同時執行。
- 解除安裝原版 Control Center 可能移除 AcpiBridge 或 DCHU 驅動程式元件，安裝輔助程式會在首次安裝、每次更新和手動執行時檢查並恢復。
- 顯示卡切換、驅動程式安裝與清理可能需要重新啟動，重新啟動前都會先確認。

## 贊賞

如果 Clevo Open Control 對你有幫助，歡迎掃描下方 QR Code 贊賞支持作者：

![贊賞 QR Code](ClevoOpenControl.Views/Assets/Donate/donate.png)

問題回報與硬體能力資訊可透過 GitHub Issues 提交。

## 授權

本專案採用 GNU General Public License v3.0 或更高版本授權，詳見 [LICENSE](LICENSE) 與 [NOTICE.md](NOTICE.md)。
隨附的第三方二進位檔案仍適用其各自授權。
