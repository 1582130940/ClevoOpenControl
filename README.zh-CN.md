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
  [English](README.md) | 简体中文 | [繁體中文](README.zh-TW.md)
</div>

> [!IMPORTANT]
> Clevo Open Control（简称 COC）是一个独立的社区项目，与 Clevo、Insyde、Intel、NVIDIA 或任何笔记本 OEM
> 厂商均无关联，也未获得其认可、赞助或授权。所有产品名称、商标、驱动与二进制载荷均归各自所有者所有，使用风险自负。

Clevo Open Control 是面向 Clevo 笔记本的开源控制面板，使用 .NET 11 与 WPF UI 构建。它通过原版 Control Center
使用的 EC、ACPI 与 DCHU 接口控制硬件；所有功能都会先检测当前机型是否支持，不支持的项目自动隐藏。

## 截图

截图由各语言 README 共用，仅在界面发生明显可见变化时更新。

| 概览 | 散热 |
| :---: | :---: |
| <img src="docs/screenshots/dashboard.png" width="100%" alt="概览" /> | <img src="docs/screenshots/cooling.png" width="100%" alt="散热" /> |
| **性能** | **灯光** |
| <img src="docs/screenshots/power.png" width="100%" alt="性能" /> | <img src="docs/screenshots/lighting.png" width="100%" alt="灯光" /> |
| **温度** | **Fn 快捷键** |
| <img src="docs/screenshots/temperature.png" width="100%" alt="温度" /> | <img src="docs/screenshots/fn.png" width="100%" alt="Fn 快捷键" /> |
| **浅色主题** | **OSD** |
| <img src="docs/screenshots/theme.png" width="100%" alt="浅色主题" /> | <img src="docs/screenshots/osd.png" width="100%" alt="OSD" /> |

## 目录

- [截图](#截图)
- [安装](#安装)
- [功能](#功能)
- [使用说明](#使用说明)
- [兼容性](#兼容性)
- [下载](#下载)
- [编译](#编译)
- [翻译](#翻译)
- [致谢](#致谢)
- [第三方组件与二进制声明](#第三方组件与二进制声明)
- [日志与清理](#日志与清理)
- [注意事项](#注意事项)
- [赞赏](#赞赏)
- [许可证](#许可证)

## 安装

> [!WARNING]
> **安装前请先卸载原版 Clevo Control Center 与 Fn hotkeys and OSD。** 两者与 COC 共用同一套 EC、ACPI 与 DCHU
> 接口，不能同时运行。原版卸载程序可能移除 AcpiBridge 或 DCHU 组件，COC 安装时会自动检查并修复。

1. 在 Windows“设置 → 应用”中卸载 **Control Center** 及其 UWP 组件，以及 **Fn hotkeys and OSD**，包名为
   `CLEVOCO.FnhotkeysandOSD`。COC 会接管两者的硬件控制与 Fn 热键功能。按提示重启电脑；BIOS 与 `ClevoXxx`
   固件工具可以保留。
2. 从 [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest) 下载最新安装包并运行。
   安装程序会根据驱动 INF 检查 `ACPI\CLV0001` 与 `ACPI\CLV0002`，缺少任一设备时会提示不支持并取消安装，
   回滚已复制的文件。其他机型或 Clevo AMI 机型暂不支持。缺少 .NET 11 Desktop Runtime 时，安装包会从微软官方
   下载并安装；失败时会给出官方下载链接，手动安装后可重新运行安装包。
3. 安装助手检查必需组件，并从随附的 `drivers\` 恢复缺失项：AcpiBridge 与 AcpiBridge1 驱动、设备
   `ACPI\CLV0001` 与 `ACPI\CLV0002`、`CCDCHUService`、应用自带的 `InsydeDCHU.dll`，以及 PawnIO 与签名模块
   `IntelMSR`、`IntelPCHThermal`、`IntelOOBMSM`、`SmbusI801`。按提示重启 Windows。
4. 首次启动会显示使用须知，说明直接读写 ACPI、EC 与硬件设置的风险。确认后进入主界面；启动时会复核 ACPI 桥设备
   与机型信息，检测到硬件变化或设备缺失时给出提示。若组件仍有缺失，概览页会显示警告，可在“设置 → 驱动与依赖”
   中运行安装助手修复。

## 功能

- **概览** — 显示 CPU、GPU、主板与电池、内存与硬盘遥测，以及性能模式、默认风扇规则、Windows 电源模式、显卡切换、
  Fn 与 Win 锁、Caps/Num/Scroll 状态和显示与音频控制。不支持的项目自动隐藏，托盘菜单与界面共用固件声明的
  性能模式列表。检测到 Control Center 进程仍在运行时显示警告。
- **自适应布局** — 各页面使用统一的响应式卡片布局，卡片保持自然高度，窗口变宽或最大化时自动增加列数并利用横向
  空间，不会把单张卡片拉成长条。概览页在默认宽度下保持原布局，最大化后显卡切换并入上方一行。
- **温度** — 显示处理器封装与各核心温度、显卡核心与显存温度、全部内存模块温度、硬盘温度与 PCH 温度；无法读取时
  显示 N/A。核心随卡片宽度自动分栏，封装温度与数值列对齐。底部趋势图可切换最近 15 分钟、1 小时或 3 小时。
- **散热控制** — 按性能模式保存风扇策略，支持寂静模式、涡轮风扇、风扇转速补偿与低延迟主动控制，以及 10 点
  PCHIP 风扇曲线。EC 风扇表固定为 10 级，自定义曲线按性能模式与风扇分别保存，仅在“自定义”模式下可编辑；
  “恢复默认”载入内置平滑模板，范围为 35–90°C、20–100%。最大与 MAX-Q 模式在 EC 忽略模式位时通过
  PK04(1)/0xC1 占空比通道强制满载，切回自动、退出或休眠恢复时还原固件控制。
- **性能** — 显示 MSR 0x610 与 RAPL 当前功耗限制、PL1 与 PL2 及时间窗、实时 CPU 封装功耗、GPU 功耗及两者合计、
  Control Center 保存值及 BIOS 默认值。可设置 PL1、PL2 与 PL1 时间，有效范围为 1–330 W、1–128 秒；PL2 时间
  未由 DCHU 单独保存，显示 N/A。提供 SpeedStep、Speed Shift EPP、NVIDIA 显卡功耗上限与 Dynamic Boost 余量。
  “Windows 功能”卡片包含硬件加速 GPU 计划（HAGS）与处理器核心解除停泊，底部为功耗趋势图。
- **遥测来源** — CPU 温度与封装功耗通过签名的 PawnIO `IntelMSR` 读取；PCH 温度使用 `IntelPCHThermal`，以
  `IntelOOBMSM` PMT 作为回退；硬盘温度优先读取原生 NVMe SMART；DDR5 内存温度通过 PawnIO `SmbusI801` 读取
  SPD5118。LibreHardwareMonitor 仅用于补充 GPU 显存结温等传感器。混合显卡处于 D3 休眠或停用时不唤醒显卡，
  暂停相关轮询，并在概览页标注状态。采样间隔可选 1、2、3、5 秒，默认 2 秒。
- **灯光** — 支持单键 RGB、3 区、4 区与 6 区 RGB 以及旧款 DCHU 15 色键盘，必要时回退 `CLEVO_GET` WMI。修改即时生效；
  单键 RGB 支持逐键闪烁，按键波纹与淡入淡出通过键盘钩子驱动。预览跟随硬件并遵循 Windows 显示动画设置。
  取色器内嵌在页面中，包含色域、色相条、16 色预设与 R/G/B/HEX 输入；当前效果不支持自定义颜色时自动置灰。
  预览下方显示当前效果、亮度、速度与颜色或分区数的配置摘要。
- **Fn 快捷键** — 取代原版 Fn hotkeys and OSD 的功能，支持 Fn 锁、Win 锁、Fn 与 Win 交换以及 Caps、Num、Scroll
  状态。Fn 页面显示固件读取的 EC 版本、Fn 锁状态和当前机型的快捷键定义；Fn 键无法重映射。性能模式、触摸板、
  Fn 锁与键盘背光使用应用 OSD，亮度、音量、静音与飞行模式使用 Windows 原生 OSD。
- **显示与音频** — 蓝光滤镜默认关闭，提供亮度、音量与静音控制。OSD 透明度默认 50%，显示时长可选 1–5 秒并默认
  2 秒，所有提示都带有居中图标徽章。
- **电池** — 显示电池图标、容量详情、充放电功率、电压与充电模式，设置后会重新读取确认；底部为电池与充放电功率趋势图。
- **内存与 NPU** — 显示插槽占用、内存类型与频率以及 Intel NPU 使用率。
- **系统信息** — 点击标题栏型号徽标查看 BIOS、EC、序列号、UUID、主板与 ACPI 桥信息。
- **设置** — 界面支持简体中文、繁体中文与英文，提供主题切换、采样间隔、独立的屏幕显示（OSD）卡片、启动行为、
  关闭时最小化到托盘、自启动任务、Control Center 屏蔽、导入并清理旧配置、统一的驱动与依赖状态列表、日志保留时间
  以及日志目录入口。
- **安装助手** — 提供本地化界面，负责组件检查、驱动安装更新与修复。
- **资源占用** — 无常驻服务，也不上传遥测。窗口隐藏或最小化时暂停遥测轮询，启用 Windows EcoQoS 并回收工作集；
  日志自动轮转清理。

## 使用说明

- **概览与遥测** — 仅显示当前机型支持且可读取的指标，隐藏项不占空间。混合显卡处于 D3 休眠时不会为了读取传感器
  而唤醒显卡，显卡卡片显示“D3 休眠”，系统或应用正常唤醒后恢复。显卡切换需要重启，操作前会先确认。关闭窗口
  默认最小化到托盘，可在设置中改为直接退出。
- **性能与温度** — PL1、PL2 与 PL1 时间通过 DCHU 写入；PL2 时间没有独立的 DCHU 字段，显示 N/A。MSR 0x610
  的实时值取决于固件是否开放 RAPL 及 BIOS 锁定状态，不可用或未配置的项目显示 N/A。SpeedStep、EPP 与核心解除
  停泊只修改 Windows 电源计划，不写 MSR；核心解除停泊仅修改交流供电，恢复值为 4%。EC 固件在高温下可能忽略过低
  的自定义风扇曲线，这是硬件保护，切回自动模式即可恢复默认策略。
- **灯光与电池** — 取色器与配置摘要即时更新。蓝光滤镜通过显示 Gamma 校准实现，在显示设置变化、分辨率或刷新率
  切换、系统唤醒后会自动重新应用。电池充电阈值仅在固件支持时显示。
- **趋势图** — 悬停图表时显示时间、曲线名称与数值。在图表上拖拽可框选时间范围放大，点击“重置缩放”按钮或双击图表
  恢复完整范围。历史数据按所选范围保存在本地，过期样本自动清理，卸载时随用户数据删除，不会上传。应用重启、
  最小化或睡眠恢复后若采样中断，只保留最新连续曲线。
- **驱动与卸载** — 安装要求同时具备 `ACPI\CLV0001` 与 `ACPI\CLV0002`，不支持的机型会收到提示并取消安装。
  首次安装和每次更新都会运行安装助手，检查并安装 AcpiBridge、AcpiBridge1、`CCDCHUService`、DCHU 与 PawnIO。
  程序运行期间也会检测组件状态，缺失时在概览页和设置页提示，可随时运行安装助手修复。不要与原版 Control Center
  或 Fn hotkeys and OSD 同时运行。

## 兼容性

Clevo Open Control 面向同时提供 `ACPI\CLV0001` 与 `ACPI\CLV0002` ACPI 桥设备的 Clevo Insyde 机型及其 OEM
机型，安装程序会检查这两项并拒绝其他机型，包括 Clevo AMI 机型。页面、开关、风扇模式、性能控制与灯光后端都由
能力探测决定，无法确认的项目一律隐藏。Flexikey 宏与超频功能不实现。

## 下载

[![下载](https://img.shields.io/badge/Download-Latest%20Installer-success?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl/releases/latest)

从 GitHub Releases 下载最新安装包。请先卸载原版 Control Center 与 Fn hotkeys and OSD，再运行安装包。安装程序会在
安装驱动前检查 Clevo Insyde ACPI 桥硬件。缺少 .NET 11 Desktop Runtime 时，安装包会从微软官方下载并安装，失败时
给出官方下载链接；随后调用安装助手完成组件检查与驱动修复。设置、趋势历史与日志保存在 `%LOCALAPPDATA%\ClevoOpenControl`，
覆盖安装会保留这些数据，卸载时一并移除。

## 编译

编译工具以便携方式放在工作目录的 `.tools\` 中，不向系统安装编译环境。驱动载荷已包含在 `drivers\` 目录中。

```text
ClevoOpenControl.slnx         解决方案
ClevoOpenControl.Core\        模型、硬件协议、遥测与系统服务
ClevoOpenControl.UI\          共享样式、控件、OSD、托盘与组合服务
ClevoOpenControl.Views\       功能页面与对话框
ClevoOpenControl\             主程序入口与主窗口
ClevoOpenControl.SetupHelper\ 本地化安装助手
ClevoOpenControl.Probe\       只读能力与遥测探测工具
drivers\                      PawnIO、AcpiBridge 驱动包与 DCHU 组件
installer\                    FluentSetup 工程
scripts\                      环境与构建脚本
```

在仓库根目录执行：

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

脚本会将便携版 .NET 11 SDK 和 FluentSetup CLI 下载到 `.tools\`，编译主程序并生成安装包。已有工具链时，只需
重建安装包：

```powershell
.\scripts\build.ps1 -Installer
```

本地预览界面：

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

安全模式不加载硬件 DLL，也不写入任何硬件或系统设置。运行环境要求 Windows 10 1809 或 Windows 11 x64，以及
PowerShell 5.1 或更高版本。

## 翻译

界面与安装辅助程序共用 `ClevoOpenControl/Assets/Lang/` 下的语言资源，语言列表由 `languages.json` 声明。资源格式、
本地化接口与新增语言的步骤见 [docs/TRANSLATION.md](docs/TRANSLATION.md)。README 翻译：
[English](README.md) · [简体中文](README.zh-CN.md) · [繁體中文](README.zh-TW.md)。

## 致谢

- **[Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** — 界面结构、卡片布局、
  导航与状态圆点样式参考。
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** — 单键 120-LED 矩阵布局与协议参考。
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** — 旧款 DCHU 命令 103 键盘协议与
  KB 类型识别参考。
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** — DCHU 15 色键盘灯效、风扇偏移与
  涡轮标志参考。
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** — PK04(1)/0xC1 占空比协议与风扇控制
  安全性研究参考。
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** — Clevo ACPI 与 WMI 接口参考。
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** — 混合显卡 D3 无唤醒检测、采样间隔与
  EcoQoS 思路参考。
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** — 核心解除停泊、HAGS 开关与蓝光滤镜恢复思路参考。
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — 补充 GPU 传感器来源。
- **[THRM](https://github.com/TIANLI0/THRM)** — 趋势图交互与历史记录持久化策略参考。

## 第三方组件与二进制声明

完整许可文本见 [NOTICE.md](NOTICE.md)。

| 组件 | 版本 | 许可证 | 用途 |
|---|---|---|---|
| [.NET SDK / .NET 11 Desktop Runtime](https://dotnet.microsoft.com/) | 11.0.101 / 11.0.x | MIT | 运行时与编译工具链 |
| [WPF UI](https://github.com/lepoco/wpfui) | 4.3.0 | MIT | Fluent 控件、主题与弹窗 |
| [NAudio.Wasapi](https://github.com/naudio/NAudio) | 22.0.0 | MIT | 音量与静音控制 |
| [TaskScheduler](https://github.com/dahall/TaskScheduler) | 2.12.2 | MIT | 自启动任务 |
| [System.Management](https://learn.microsoft.com/dotnet/api/system.management) | 11.0.1 | MIT | WMI 查询与回退 |
| [FluentSetup](https://github.com/TIANLI0/FluentSetup) | 1.6.1 | MIT | 安装包构建 |
| [PawnIO](https://github.com/namazso/PawnIO) | 2.2.0 | LGPL-2.1-or-later | MSR、PCH 与 SMBus 遥测 |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | 补充 GPU 传感器 |
| [Fluent System Icons](https://github.com/microsoft/fluentui-system-icons) | — | MIT | WPF UI 图标字体 |
| AcpiBridge、AcpiBridge1 与 DCHU 驱动包 | 1.0.0.9 / 7.0.67.0 | OEM | ACPI 桥与 DCHU 组件 |

`drivers\AcpiBridge*`、`drivers\DCHU\InsydeDCHU.dll` 与 `drivers\PawnIO_setup.exe` 是原样分发的厂商或上游
二进制文件，版权归各自所有者所有，不属于本项目的 GPL 许可范围。本项目不主张对任何厂商二进制、驱动、固件或商标的
所有权。

## 日志与清理

设置、趋势历史与日志统一存放在 `%LOCALAPPDATA%\ClevoOpenControl`，包括 `settings.json`、`trend-history.bin`
与 `logs\` 下的 `app.log`、`setup-helper.log`。日志只在发生事件或错误时写入，重复消息会自动合并；超过大小上限后
自动轮转并保留一个备份，过期日志按设置中的保留时间清理，默认保留 3 天。设置页的“打开日志目录”可直接打开该文件夹。

“导入并清理”优先调用 Control Center 与 Fn hotkeys and OSD 的卸载路径，清除 UWP 与 MSI 包、残留服务、安装目录、
快捷方式、启动项及不支持的配置文件，并保留驱动库中的 `CCDCHUService`。其他用户配置、`WindowsApps` 与系统管理
的目录不会被手动删除。

## 注意事项

- EC、ACPI 与 MSR 写入可能导致笔记本不稳定。请仅在自己拥有的硬件上使用应用提供的功能；风扇曲线、风扇偏移、功耗
  限制、显卡功耗上限、显卡切换、充电阈值与驱动更新风险自负。
- 请先卸载原版 Control Center 与 Fn hotkeys and OSD 再安装 COC，不要同时运行。
- 卸载原版 Control Center 可能移除 AcpiBridge 或 DCHU 驱动组件，安装助手会在首次安装、每次更新和手动运行时检查并恢复。
- 显卡切换、驱动安装与清理可能需要重启，重启前都会先确认。

## 赞赏

如果 Clevo Open Control 对你有帮助，欢迎扫描下方二维码支持作者：

![赞赏二维码](ClevoOpenControl.Views/Assets/Donate/donate.png)

问题反馈与硬件能力信息可通过 GitHub Issues 提交。

## 许可证

本项目采用 GNU General Public License v3.0 或更高版本授权，详见 [LICENSE](LICENSE) 与 [NOTICE.md](NOTICE.md)。
随附的第三方二进制文件仍适用其各自许可证。
