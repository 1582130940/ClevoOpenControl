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

Clevo Open Control 是一款適用於 Clevo 筆記型電腦的開源控制面板，基於 .NET 11、WinUI 3（Windows App SDK 2.7.2）與
Rust 原生核心建置。它使用與原版 Control Center 相同的 EC、ACPI 與 DCHU 介面；不支援的控制項會依偵測到的硬體能力自動隱藏、停用或設為唯讀。

## 截圖

以下預覽來自安全模式下的模擬裝置與讀數，實際可用控制項依機型而異。除語言特定的系統匣與 OSD 截圖外，其餘截圖均為各語言共用的簡體中文介面。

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
- [相容性](#相容性)
- [下載](#下載)
- [編譯](#編譯)
- [翻譯](#翻譯)
- [致謝](#致謝)
- [第三方元件與二進位檔案聲明](#第三方元件與二進位檔案聲明)
- [注意事項](#注意事項)
- [贊助](#贊助)
- [授權](#授權)

## 安裝

> [!WARNING]
> **安裝前請先解除安裝原版 Clevo Control Center 與 Fn hotkeys and OSD。** 兩者與 COC 共用同一套 EC、ACPI 與 DCHU
> 介面，不能同時執行。若解除安裝原版時移除了 AcpiBridge 或 DCHU 元件，COC 安裝時會自動檢查並修復。

1. 在 Windows「設定 → 應用程式」中解除安裝 **Control Center**（含 UWP 元件）及 **Fn hotkeys and OSD**（`CLEVOCO.FnhotkeysandOSD`），依提示重新啟動；BIOS 與 `ClevoXxx` 韌體工具可保留。
2. 從 [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest) 下載並執行最新安裝程式。安裝程式內建自包含 .NET 11 執行階段，並在修改驅動程式前檢查受支援的 Clevo 平台。無人值守安裝可在系統管理員命令列加上 `/quiet` 或 `/silent`。
3. 安裝助手僅依目前硬體需求安裝或修復缺少、過舊的驅動程式元件（AcpiBridge、按需安裝 `CCDCHUService`，以及在受支援的 Intel / AMD 17h–1Ah 處理器上安裝 PawnIO）。若提示重新啟動，請重新啟動後再確認驅動程式狀態。
4. 首次啟動確認使用須知後即可進入主介面，日後可隨時於「設定 → 驅動程式與必要元件」檢查或修復驅動程式。

## 功能

- **總覽** — 集中顯示 CPU、GPU、主機板、電池、記憶體、NPU 與硬碟遙測，以及效能模式、預設風扇規則、Windows 電源模式、顯示卡切換、內螢幕顯示模式、鎖定鍵狀態、亮度、音量與藍光濾鏡。多顯示卡機型可切換檢視各顯示卡讀數；混合顯示卡處於 D3 休眠時不會喚醒它。
- **散熱** — 支援自動、最大、MAX-Q、靜音、自訂等風扇模式，以及受支援機型的風扇偏移、渦輪、寂靜模式與一次性風扇除塵（約 60 秒）。支援 10 點曲線（依效能模式與風扇分別儲存）或經典 4 點曲線編輯與 JSON 匯入匯出、可選軟體主動溫控，以及最多四個風扇即時轉速與佔空比顯示。
- **效能** — 即時功耗讀數（含 Intel RAPL 域功耗與 12VHPWR）、CPU PL1/PL2 與 PL1 時間調整（並列顯示韌體與暫存器讀數）、NVIDIA 顯示卡功耗上限，以及 Windows 處理器原則（HAGS、動態處理器狀態、依核心類別獨立設定接電/電池 EPP 與最高頻率、核心不休眠、PCIe ASPM）。
- **溫度與趨勢** — 處理器封裝、最高核心與各核心溫度、PCH、顯示卡核心/熱點/顯示記憶體、Intel SMBus DDR5 記憶體與 NVMe 雙溫度讀數。趨勢圖支援 15 分鐘 / 1 小時 / 3 小時切換、游標讀數、拖曳縮放、隱藏視窗持續記錄，以及休眠、恢復與效能模式切換標記。
- **顯示卡活動** — 檢視佔用內顯或獨立顯示卡的應用程式並關閉指定程式；在混合或動態模式且未外接顯示器至獨立顯示卡時，支援短暫重新啟動獨立顯示卡使其進入低耗電狀態。
- **燈光** — 支援單色白背光、舊式 1/3 區 RGB、現代 4–6 區 RGB、單鍵 120 鍵 RGB（支援拖曳塗色與逐列填色/清除）與燈條控制，提供開機背光開關、可選 RGB 閒置計時器、內嵌取色器、預設、立即熄滅/恢復上次燈光以及動態預覽。
- **其他、Fn 快捷鍵與 OSD** — 取代原版 Fn hotkeys and OSD，支援 Fn 鎖、Win 鎖、Fn/Win 互換、鎖定鍵狀態與韌體 Fn 快捷鍵清單；亮度、音量、靜音與飛航模式使用 Windows 原生 OSD，硬體切換使用可調不透明度與時長的應用程式 OSD。
- **電池** — 充放電狀態與功率/電壓趨勢、容量、電池健康度（保留超過 100% 的真實讀數）、狀態評估、循環次數、損耗、韌體識別資訊與充電保護閾值。
- **系統資訊** — 點擊標題列型號檢視 BIOS、EC、Intel ME、序號、UUID、主機板與 ACPI 橋接資訊；點擊內螢幕型號檢視完整 EDID 參數。
- **設定、系統匣與背景執行** — 支援簡/繁/英三語、淺色/深色/跟隨系統佈景主題、1/2/3/5 秒取樣間隔、顯示記憶體晶片/等效頻率切換、效率模式（隱藏或最小化時自動啟用 EcoQoS 並回收記憶體）、自動更新檢查、Control Center 隔離/匯入/清理、診斷包匯出與支援鍵盤導覽的系統匣選單。關閉至系統匣後釋放主視窗，系統匣、OSD、Fn 快捷鍵與主動溫控持續在背景駐留。

## 相容性

COC 需要系統管理員權限，支援 **Windows 10 1809+** 或 **Windows 11 23H2+（x64）**。

| 平台類型 | 辨識方式 | 支援範圍 |
|---|---|---|
| 現代 Clevo（DCHU） | `ACPI\CLV0001` 或 `ACPI\CLV0002` | 依能力探測開放全部受支援功能（效能、散熱、燈光、充電閾值、顯示卡切換、Fn 快捷鍵等） |
| DCHU 之前的 AMI/Insyde | 舊版 `CLEVO_GET` WMI（`ACPI\PNP0C14\0_0`） | 效能模式、風扇遙測與模式、4 點曲線、充電限值、Fn 快捷鍵、舊式鍵盤燈光 |
| 更舊的 Clevo EC 機型 | Clevo PCI 子系統 `0x1558`（無 DCHU/WMI） | 透過 PawnIO 讀取處理器/顯示卡溫度、最多 3 路風扇遙測及自動/最大風扇控制 |

硬體 ID 相符不保證所有功能皆可用，不支援的控制項會自動隱藏。Flexikey 巨集與 CPU/GPU 超頻尚未實作。

- **遙測與驅動程式相依**：Intel 與 AMD 17h–1Ah 處理器遙測使用內建簽章 PawnIO 模組（AMD 僅唯讀）；NVIDIA 遙測與功耗上限依賴已安裝的 NVIDIA 驅動程式（`nvml.dll` / `nvidia-smi`）；AMD 顯示卡感測器依賴 AMD 顯示驅動程式；NPU 使用率需 Windows 11 及支援 ComputeAccelerator 計數器的驅動程式；HAGS 與獨立顯示卡重新啟動需 Windows 10 2004+。
- 詳細架構、驅動程式備援與協定說明見 [docs/PLATFORM.md](docs/PLATFORM.md) 與 [docs/CC_REFERENCE.md](docs/CC_REFERENCE.md)。

## 下載

[![下載](https://img.shields.io/badge/Download-Latest%20Installer-success?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl/releases/latest)

**請始終使用最新版本。** 舊版本不再提供支援。COC 預設每 24 小時檢查一次 GitHub Releases（可在「設定 → 更新」或「關於」頁調整或手動檢查）。

安裝版將設定、趨勢歷史與日誌儲存在 `%LOCALAPPDATA%\ClevoOpenControl`，本機編譯版儲存在可執行檔旁。覆蓋安裝會保留使用者資料並移除舊版遺留檔案；解除安裝時會移除安裝檔案、自動啟動工作及 LocalAppData 資料。

## 編譯

建置工具以可攜方式放在 `.tools\` 中，不向系統安裝任何環境；驅動程式套件位於 `drivers\`。需 Windows 10 1809+ 或 Windows 11 23H2+（x64）與 PowerShell 5.1 / 7。

```text
ClevoOpenControl.slnx         解決方案
ClevoOpenControl.Core\        模型、硬體協定、遙測與系統服務
ClevoOpenControl.UI\          共用樣式、控制項、OSD 與系統匣
ClevoOpenControl.Views\       功能頁面與對話方塊
ClevoOpenControl\             應用程式入口與主視窗
ClevoOpenControl.SetupHelper\ 在地化安裝與驅動程式修復助手
ClevoOpenControl.Probe\       唯讀能力與遙測探測工具
ClevoOpenControl.Tests\       離線回歸測試（不隨應用程式安裝）
native\                       Rust 工作區（coc_native.dll、coc-core-service.exe）
drivers\                      PawnIO、AcpiBridge 套件與 DCHU 函式庫
installer\                    FluentSetup 專案
scripts\                      環境、建置、測試與清理腳本
```

```powershell
# 首次建置：下載可攜工具鏈至 .tools\，編譯並產生安裝程式
.\scripts\setup-env.ps1 -Build -Installer

# 已有工具鏈時重建安裝程式
.\scripts\build.ps1 -Installer

# 執行離線語言、C# 與 Rust 測試（不啟動主程式）
.\scripts\test.ps1

# 清理建置產物與舊快取（加 -All 可同時清除 NuGet/Cargo 快取）
.\scripts\clean.ps1

# 安全模式本機預覽（需系統管理員權限，使用模擬硬體）
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

## 翻譯

介面、安裝助手與更新日誌語言檔案位於 `ClevoOpenControl/Assets/Lang/` 與 `ClevoOpenControl/Assets/Changelog/`，格式規範與新增語言步驟見 [docs/TRANSLATION.md](docs/TRANSLATION.md)。README 語言：[English](README.md) · [简体中文](README.zh-Hans.md) · 繁體中文。

## 致謝

- **[Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** — 介面結構、卡片版面、導覽與狀態圓點樣式。
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** — 單鍵 120-LED 矩陣版面與協定參考。
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** — 舊版 DCHU 103 鍵盤協定與鍵盤類型辨識。
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** — DCHU 燈光、風扇偏移與渦輪旗標參考。
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** — 手動風扇佔空比協定與安全研究參考。
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** — Clevo ACPI/WMI 介面參考。
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** — GPU D3 無喚醒偵測、取樣間隔與 EcoQoS 思路。
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** — 核心不休眠、HAGS 開關與藍光濾鏡思路。
- **[THRM](https://github.com/TIANLI0/THRM)** — 趨勢歷史/時間軸、IPC 強化與感測器監控參考。
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — 背景備援感測器。
- **[Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)** — 單色與彩色介面圖示。
- **[思源黑體 Source Han Sans](https://github.com/adobe-fonts/source-han-sans)** — 內建介面可變字型（2.005R 中國與台灣子集，SIL OFL 1.1，© 2014–2025 Adobe）。

完整上游清單、協定參考與原生 Rust 架構見 [docs/UPSTREAMS.md](docs/UPSTREAMS.md)、[docs/CC_REFERENCE.md](docs/CC_REFERENCE.md) 與 [docs/RUST_PLAN.md](docs/RUST_PLAN.md)。

## 第三方元件與二進位檔案聲明

完整授權聲明與全文見 [NOTICE.md](NOTICE.md)。

| 元件 | 版本 | 授權 | 用途 |
|---|---|---|---|
| [.NET SDK / .NET 11 Runtime](https://dotnet.microsoft.com/) | 11.0.101 / 11.0.x | MIT | 執行階段與建置工具鏈 |
| [Rust](https://www.rust-lang.org/) | 1.100.1 | MIT / Apache-2.0 | 原生核心建置工具鏈 |
| [GNU binutils](https://www.gnu.org/software/binutils/) | 2.47 | GPL-3.0-or-later | Rust 建置用可攜組譯器與 dlltool |
| [windows-rs（`windows-sys`）](https://github.com/microsoft/windows-rs) | 0.101.0 | MIT / Apache-2.0 | 原生核心 Win32 繫結 |
| [Windows App SDK（WinUI）](https://learn.microsoft.com/windows/apps/windows-app-sdk/) | 2.7.2 | MIT | WinUI 3 框架與控制項 |
| [NAudio.Wasapi](https://github.com/naudio/NAudio) | 3.4.0 | MIT | 音量與靜音控制 |
| [TaskScheduler](https://github.com/dahall/TaskScheduler) | 2.12.2 | MIT | 開機自動啟動工作 |
| [System.Management](https://learn.microsoft.com/dotnet/api/system.management) | 11.0.1 | MIT | WMI 查詢 |
| [FluentSetup](https://github.com/TIANLI0/FluentSetup) | 1.6.1 | MIT | 安裝程式建置 |
| [PawnIO](https://github.com/namazso/PawnIO) | 2.2.0 | LGPL-2.1-or-later | Intel、唯讀 AMD 17h–1Ah 與舊版 Clevo EC 遙測 |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | 備援感測器 |
| [Lucide](https://github.com/lucide-icons/lucide) | 1.94.0 | ISC / MIT | 保留的 GPU、風扇與風力圖示 |
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) | — | MIT | 介面圖示 |
| [思源黑體 Source Han Sans](https://github.com/adobe-fonts/source-han-sans) | 2.005R | SIL OFL 1.1 | 內建介面可變字型（CN/TW） |
| AcpiBridge / AcpiBridge1 / DCHU | 1.0.0.9 / 7.0.67.0 | OEM | ACPI 橋接與 DCHU 元件 |

`drivers\AcpiBridge*`、`drivers\DCHU\InsydeDCHU.dll` 與 `drivers\PawnIO_setup.exe` 為原樣分發的第三方二進位檔案，遵循各自授權，不屬於本專案的 GPL 授權範圍。

## 注意事項

- **硬體風險**：EC/ACPI 寫入、風扇曲線、功耗限制、顯示卡切換、充電閾值與驅動程式更新可能導致裝置不穩定，請僅於自有硬體謹慎使用，風險自負。
- **禁止並存**：切勿與原版 Control Center 或 Fn hotkeys and OSD 同時執行。
- **Control Center 工具**：**隔離**、**匯入 CC 設定**與**清理 CC** 為獨立操作；如需保留舊設定請先匯入再清理，清理不會移除 `CCDCHUService` 或驅動程式存放區。
- **顯示卡管理**：關閉佔用程式或短暫重新啟動獨立顯示卡會結束對應處理程序，操作前請先儲存工作；顯示卡切換、驅動程式變更與清理可能提示重新啟動。
- **隱私與日誌**：不上傳任何遙測資料（更新檢查與關於頁僅讀取 GitHub 公開資訊）。日誌僅記錄啟動環境與異常，自動輪替並依保留期清理（預設 3 天）；分享診斷包 ZIP 前請檢查其中的序號與本機路徑。

## 贊助

如果 Clevo Open Control 對你有幫助，歡迎掃描下方 QR Code 贊助支持作者：

![贊助 QR Code](ClevoOpenControl.Views/Assets/Donate/donate_qr.png)

歡迎透過 GitHub Issues 回報問題或提供機型硬體能力資訊。

## 授權

本專案採用 GNU General Public License v3.0 或更高版本授權，詳見 [LICENSE](LICENSE) 與 [NOTICE.md](NOTICE.md)。隨附的第三方二進位檔案仍適用各自授權。
