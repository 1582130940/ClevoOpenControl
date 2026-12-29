<div align="center">
  <img height="128" src="assets/logo.png" alt="Clevo Open Control 图标">

  # Clevo Open Control

  [![最新版本](https://img.shields.io/github/v/release/1582130940/ClevoOpenControl?logo=github&logoColor=white&color=blue&label=version)](https://github.com/1582130940/ClevoOpenControl/releases/latest)
  [![更新日期](https://img.shields.io/github/release-date/1582130940/ClevoOpenControl?logo=github&label=updated)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![下载次数](https://img.shields.io/github/downloads/1582130940/ClevoOpenControl/total?color=brightgreen)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![许可证](https://img.shields.io/github/license/1582130940/ClevoOpenControl?color=informational&logo=gnu&logoColor=white&label=license)](LICENSE)
  <br>
  [![平台](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D6?logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  [![目标框架](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
  [![架构](https://img.shields.io/badge/Arch-x64-informational?logo=intel&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  <br>
  [English](README.md) | 简体中文 | [繁體中文](README.zh-Hant.md)
</div>

> [!IMPORTANT]
> Clevo Open Control（简称 COC）是一个独立的社区项目，与 Clevo、Insyde、Intel、NVIDIA 或任何笔记本 OEM
> 厂商均无关联，也未获得其认可、赞助或授权。所有产品名称、商标、驱动与二进制载荷均归各自所有者所有，使用风险自负。

Clevo Open Control 是一款适用于 Clevo 笔记本的开源控制面板，基于 .NET 11、WinUI 3（Windows App SDK 2.7.2）与
Rust 原生核心构建。它使用与原版 Control Center 相同的 EC、ACPI 与 DCHU 接口；不支持的控件会根据检测到的硬件能力自动隐藏、禁用或设为只读。

## 截图

以下预览来自安全模式下的模拟设备和读数，实际可用控件取决于机型。除语言特定的托盘和 OSD 截图外，其余截图为各语言共用的简体中文界面。

| 概览 | 散热 |
| :---: | :---: |
| <img src="docs/screenshots/dashboard.png" width="100%" alt="概览" /> | <img src="docs/screenshots/cooling.png" width="100%" alt="散热" /> |
| **性能** | **灯光** |
| <img src="docs/screenshots/power.png" width="100%" alt="性能" /> | <img src="docs/screenshots/lighting.png" width="100%" alt="灯光" /> |
| **温度** | **其他** |
| <img src="docs/screenshots/temperature.png" width="100%" alt="温度" /> | <img src="docs/screenshots/misc.png" width="100%" alt="其他" /> |
| **电池** | **设置** |
| <img src="docs/screenshots/battery.png" width="100%" alt="电池" /> | <img src="docs/screenshots/settings.png" width="100%" alt="设置" /> |
| **浅色主题** | **托盘菜单 · OSD** |
| <img src="docs/screenshots/theme.png" width="100%" alt="浅色主题" /> | <img src="docs/screenshots/tray-zh-Hans.png" width="48%" alt="托盘菜单" /> <img src="docs/screenshots/osd-zh-Hans.png" width="48%" alt="OSD" /> |

## 目录

- [截图](#截图)
- [安装](#安装)
- [功能](#功能)
- [兼容性](#兼容性)
- [下载](#下载)
- [编译](#编译)
- [翻译](#翻译)
- [致谢](#致谢)
- [第三方组件与二进制声明](#第三方组件与二进制声明)
- [注意事项](#注意事项)
- [赞赏](#赞赏)
- [许可证](#许可证)

## 安装

> [!WARNING]
> **安装前请先卸载原版 Clevo Control Center 与 Fn hotkeys and OSD。** 两者与 COC 共用同一套 EC、ACPI 与 DCHU
> 接口，不能同时运行。若卸载原版时移除了 AcpiBridge 或 DCHU 组件，COC 安装时会自动检查并修复。

1. 在 Windows“设置 → 应用”中卸载 **Control Center**（含 UWP 组件）及 **Fn hotkeys and OSD**（`CLEVOCO.FnhotkeysandOSD`），按提示重启；BIOS 与 `ClevoXxx` 固件工具可保留。
2. 从 [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest) 下载并运行最新安装包。安装包内置自包含 .NET 11 运行时，并在修改驱动前校验受支持的 Clevo 平台。无人值守安装可在管理员命令行附加 `/quiet` 或 `/silent`。
3. 安装助手仅按当前硬件需求安装或修复缺失、过旧的驱动组件（AcpiBridge、按需安装 `CCDCHUService`，以及在受支持的 Intel / AMD 17h–1Ah 处理器上安装 PawnIO）。如提示重启，请重启后再确认驱动状态。
4. 首次启动确认使用须知后即可进入主界面，后续可随时在“设置 → 驱动与必备组件”中检查或修复驱动。

## 功能

- **概览** — 集中展示 CPU、GPU、主板、电池、内存、NPU 与硬盘遥测，以及性能模式、默认风扇规则、Windows 电源模式、显卡切换、内屏显示模式、锁定键状态、亮度、音量与蓝光滤镜。多显卡机型可切换查看各显卡读数；混合显卡处于 D3 休眠时不会唤醒它。
- **散热** — 支持自动、最大、MAX-Q、静音、自定义等风扇模式，以及受支持机型的风扇偏移、涡轮、寂静模式与一次性风扇除尘（约 60 秒）。支持 10 点曲线（按性能模式与风扇分别保存）或经典 4 点曲线编辑与 JSON 导入导出、可选软件主动温控，以及最多四路风扇实时转速与占空比显示。
- **性能** — 实时功耗读数（含 Intel RAPL 域功耗与 12VHPWR）、CPU PL1/PL2 与 PL1 时间调整（并列展示固件与寄存器读数）、NVIDIA 显卡功耗上限，以及 Windows 处理器策略（HAGS、动态处理器状态、按核心类别独立设置交流/电池 EPP 与最高频率、核心不休眠、PCIe ASPM）。
- **温度与趋势** — 处理器封装、最高核心与各核心温度、PCH、显卡核心/热点/显存、Intel SMBus DDR5 内存与 NVMe 双温度读数。趋势图支持 15 分钟 / 1 小时 / 3 小时切换、悬停读数、拖拽缩放、隐藏窗口持续记录，以及休眠、恢复与性能模式切换标记。
- **显卡活动** — 查看占用核显或独显的应用并关闭指定应用；在混合或动态模式且无显示器连至独显时，支持短暂重启独显使其进入低功耗状态。
- **灯光** — 支持单色白背光、旧式 1/3 区 RGB、现代 4–6 区 RGB、单键 120 键 RGB（支持拖拽涂色与按行填充/清除）与灯条控制，提供开机背光开关、可选 RGB 空闲计时器、内嵌取色器、预设、立即熄灭/恢复上次灯光以及动态预览。
- **其他、Fn 热键与 OSD** — 取代原版 Fn hotkeys and OSD，支持 Fn 锁、Win 锁、Fn/Win 互换、锁定键状态与固件 Fn 快捷键列表；亮度、音量、静音与飞行模式使用 Windows 原生 OSD，硬件切换使用可调透明度与时长的应用 OSD。
- **电池** — 充放电状态与功率/电压趋势、容量、电池健康度（保留超过 100% 的真实读数）、状态评估、循环次数、损耗、固件识别信息与充电保护阈值。
- **系统信息** — 点击标题栏型号查看 BIOS、EC、Intel ME、序列号、UUID、主板与 ACPI 桥信息；点击内屏型号查看完整 EDID 参数。
- **设置、托盘与后台运行** — 支持简/繁/英三语、浅色/深色/跟随系统主题、1/2/3/5 秒采样间隔、显存芯片/等效频率切换、效率模式（隐藏或最小化时自动启用 EcoQoS 并回收内存）、自动更新检查、Control Center 屏蔽/导入/清理、诊断包导出与支持键盘导航的托盘菜单。关闭到托盘后释放主窗口，托盘、OSD、Fn 热键与主动温控继续在后台驻留。

## 兼容性

COC 需要管理员权限，支持 **Windows 10 1809+** 或 **Windows 11 23H2+（x64）**。

| 平台类型 | 识别方式 | 支持范围 |
|---|---|---|
| 现代 Clevo（DCHU） | `ACPI\CLV0001` 或 `ACPI\CLV0002` | 按能力探测开放全部受支持功能（性能、散热、灯光、充电阈值、显卡切换、Fn 热键等） |
| DCHU 之前的 AMI/Insyde | 旧版 `CLEVO_GET` WMI（`ACPI\PNP0C14\0_0`） | 性能模式、风扇遥测与模式、4 点曲线、充电限值、Fn 热键、旧式键盘灯光 |
| 更老的 Clevo EC 机型 | Clevo PCI 子系统 `0x1558`（无 DCHU/WMI） | 通过 PawnIO 读取处理器/显卡温度、最多 3 路风扇遥测及自动/最大风扇控制 |

硬件 ID 匹配不保证所有功能可用，不支持的控制项会自动隐藏。Flexikey 宏与 CPU/GPU 超频未实现。

- **遥测与驱动依赖**：Intel 与 AMD 17h–1Ah 处理器遥测使用内置签名 PawnIO 模块（AMD 仅只读）；NVIDIA 遥测与功耗上限依赖已安装的 NVIDIA 驱动（`nvml.dll` / `nvidia-smi`）；AMD 显卡传感器依赖 AMD 显示驱动；NPU 使用率需 Windows 11 及支持 ComputeAccelerator 计数器的驱动；HAGS 与独显重启需 Windows 10 2004+。
- 详细架构、驱动回退与协议说明见 [docs/PLATFORM.md](docs/PLATFORM.md) 与 [docs/CC_REFERENCE.md](docs/CC_REFERENCE.md)。

## 下载

[![下载](https://img.shields.io/badge/Download-Latest%20Installer-success?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl/releases/latest)

**请始终使用最新版本。** 旧版本不再提供支持。COC 默认每 24 小时检查一次 GitHub Releases（可在“设置 → 更新”或“关于”页调整或手动检查）。

安装版将设置、趋势历史与日志保存在 `%LOCALAPPDATA%\ClevoOpenControl`，本地编译版保存在可执行文件旁。覆盖安装保留用户数据并清理旧版遗留文件；卸载时移除安装文件、自启动任务及 LocalAppData 数据。

## 编译

构建工具以便携方式放在 `.tools\` 中，不向系统安装任何环境；驱动载荷位于 `drivers\`。需 Windows 10 1809+ 或 Windows 11 23H2+（x64）与 PowerShell 5.1 / 7。

```text
ClevoOpenControl.slnx         解决方案
ClevoOpenControl.Core\        模型、硬件协议、遥测与系统服务
ClevoOpenControl.UI\          共享样式、控件、OSD 与托盘
ClevoOpenControl.Views\       功能页面与对话框
ClevoOpenControl\             主程序入口与主窗口
ClevoOpenControl.SetupHelper\ 本地化安装与驱动修复助手
ClevoOpenControl.Probe\       只读能力与遥测探测工具
ClevoOpenControl.Tests\       离线回归测试（不随应用安装）
native\                       Rust 工作区（coc_native.dll、coc-core-service.exe）
drivers\                      PawnIO、AcpiBridge 驱动包与 DCHU 库
installer\                    FluentSetup 工程
scripts\                      环境、构建、测试与清理脚本
```

```powershell
# 首次构建：下载便携工具链到 .tools\，编译并生成安装包
.\scripts\setup-env.ps1 -Build -Installer

# 已有工具链时重建安装包
.\scripts\build.ps1 -Installer

# 运行离线语言、C# 与 Rust 测试（不启动主程序）
.\scripts\test.ps1

# 清理构建产物与旧缓存（加 -All 可同时清除 NuGet/Cargo 缓存）
.\scripts\clean.ps1

# 安全模式本地预览（需管理员权限，使用模拟硬件）
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

## 翻译

界面、安装助手与更新日志语言文件位于 `ClevoOpenControl/Assets/Lang/` 与 `ClevoOpenControl/Assets/Changelog/`，格式规范与新增语言步骤见 [docs/TRANSLATION.md](docs/TRANSLATION.md)。README 语言：[English](README.md) · 简体中文 · [繁體中文](README.zh-Hant.md)。

## 致谢

- **[Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** — 界面结构、卡片布局、导航与状态圆点样式。
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** — 单键 120-LED 矩阵布局与协议参考。
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** — 旧版 DCHU 103 键盘协议与键盘类型识别。
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** — DCHU 灯光、风扇偏移与涡轮标志参考。
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** — 手动风扇占空比协议与安全研究参考。
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** — Clevo ACPI/WMI 接口参考。
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** — GPU D3 无唤醒检测、采样间隔与 EcoQoS 思路。
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** — 核心不休眠、HAGS 开关与蓝光滤镜思路。
- **[THRM](https://github.com/TIANLI0/THRM)** — 趋势历史/时间轴、IPC 加固与传感器监控参考。
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — 后台后备传感器。
- **[Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)** — 单色与彩色界面图标。
- **[思源黑体 Source Han Sans](https://github.com/adobe-fonts/source-han-sans)** — 内置界面可变字体（2.005R 中国与台湾子集，SIL OFL 1.1，© 2014–2025 Adobe）。

完整上游清单、协议参考与原生 Rust 架构见 [docs/UPSTREAMS.md](docs/UPSTREAMS.md)、[docs/CC_REFERENCE.md](docs/CC_REFERENCE.md) 与 [docs/RUST_PLAN.md](docs/RUST_PLAN.md)。

## 第三方组件与二进制声明

完整许可声明与文本见 [NOTICE.md](NOTICE.md)。

| 组件 | 版本 | 许可证 | 用途 |
|---|---|---|---|
| [.NET SDK / .NET 11 Runtime](https://dotnet.microsoft.com/) | 11.0.101 / 11.0.x | MIT | 运行时与构建工具链 |
| [Rust](https://www.rust-lang.org/) | 1.100.1 | MIT / Apache-2.0 | 原生核心构建工具链 |
| [GNU binutils](https://www.gnu.org/software/binutils/) | 2.47 | GPL-3.0-or-later | Rust 构建用便携汇编器与 dlltool |
| [windows-rs（`windows-sys`）](https://github.com/microsoft/windows-rs) | 0.101.0 | MIT / Apache-2.0 | 原生核心 Win32 绑定 |
| [Windows App SDK（WinUI）](https://learn.microsoft.com/windows/apps/windows-app-sdk/) | 2.7.2 | MIT | WinUI 3 框架与控件 |
| [NAudio.Wasapi](https://github.com/naudio/NAudio) | 3.4.0 | MIT | 音量与静音控制 |
| [TaskScheduler](https://github.com/dahall/TaskScheduler) | 2.12.2 | MIT | 开机自启动任务 |
| [System.Management](https://learn.microsoft.com/dotnet/api/system.management) | 11.0.1 | MIT | WMI 查询 |
| [FluentSetup](https://github.com/TIANLI0/FluentSetup) | 1.6.1 | MIT | 安装包构建 |
| [PawnIO](https://github.com/namazso/PawnIO) | 2.2.0 | LGPL-2.1-or-later | Intel、只读 AMD 17h–1Ah 与旧版 Clevo EC 遥测 |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | 后备传感器 |
| [Lucide](https://github.com/lucide-icons/lucide) | 1.94.0 | ISC / MIT | 保留的 GPU、风扇与风力图标 |
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) | — | MIT | 界面图标 |
| [思源黑体 Source Han Sans](https://github.com/adobe-fonts/source-han-sans) | 2.005R | SIL OFL 1.1 | 内置界面可变字体（CN/TW） |
| AcpiBridge / AcpiBridge1 / DCHU | 1.0.0.9 / 7.0.67.0 | OEM | ACPI 桥与 DCHU 组件 |

`drivers\AcpiBridge*`、`drivers\DCHU\InsydeDCHU.dll` 与 `drivers\PawnIO_setup.exe` 为原样分发的第三方二进制文件，遵循各自许可证，不属于本项目的 GPL 许可范围。

## 注意事项

- **硬件风险**：EC/ACPI 写入、风扇曲线、功耗限制、显卡切换、充电阈值与驱动更新可能导致设备不稳定，请仅在自有硬件上谨慎使用，风险自负。
- **禁止并存**：切勿与原版 Control Center 或 Fn hotkeys and OSD 同时运行。
- **Control Center 工具**：**屏蔽**、**导入 CC 配置**与**清理 CC** 为独立操作；如需保留旧配置请先导入再清理，清理不会移除 `CCDCHUService` 或驱动存储。
- **显卡管理**：关闭占用应用或短暂重启独显会结束对应进程，操作前请保存工作；显卡切换、驱动变更与清理可能提示重启。
- **隐私与日志**：不上传任何遥测数据（更新检查与关于页仅读取 GitHub 公开信息）。日志仅记录启动上下文与异常，自动轮转并按保留期清理（默认 3 天）；分享诊断包 ZIP 前请检查其中的序列号与本地路径。

## 赞赏

如果 Clevo Open Control 对你有帮助，欢迎扫描下方二维码支持作者：

![赞赏二维码](ClevoOpenControl.Views/Assets/Donate/donate_qr.png)

欢迎通过 GitHub Issues 反馈问题或提供机型硬件能力信息。

## 许可证

本项目采用 GNU General Public License v3.0 或更高版本授权，详见 [LICENSE](LICENSE) 与 [NOTICE.md](NOTICE.md)。随附的第三方二进制文件仍适用各自许可证。
