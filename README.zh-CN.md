<div align="center">
  <img height="128" src="assets/logo.png" alt="Clevo Open Control 图标">

  # Clevo Open Control

  [![最新版本](https://img.shields.io/github/v/release/1582130940/ClevoOpenControl?logo=github&color=blue&label=version)](https://github.com/1582130940/ClevoOpenControl/releases/latest)
  [![更新日期](https://img.shields.io/github/release-date/1582130940/ClevoOpenControl?label=updated)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![下载次数](https://img.shields.io/github/downloads/1582130940/ClevoOpenControl/total?color=brightgreen)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![许可证](https://img.shields.io/github/license/1582130940/ClevoOpenControl?color=informational&logo=gnu&label=license)](LICENSE)
  <br>
  [![平台](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D6?logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  [![目标框架](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
  [![架构](https://img.shields.io/badge/Arch-x64-informational?logo=intel&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  <br>
  [English](README.md) | 简体中文
</div>

> [!IMPORTANT]
> Clevo Open Control 是一个独立的社区项目，与蓝天（Clevo）、Insyde、Intel、NVIDIA 或任何笔记本 OEM 厂商均无关联，
> 也未获得其认可、赞助或授权。所有产品名称与商标归各自所有者所有，使用风险自负。

Clevo Open Control（简称 COC）是一个面向配备 Insyde ACPI 桥的蓝天笔记本的独立开源控制面板，使用 .NET 11 与
WPF UI 构建，操作与蓝天 Control Center 相同的 EC/ACPI 接口，所有硬件功能均经过能力探测后才显示。

## 安装教程

> [!WARNING]
> **安装 Clevo Open Control（COC）前，请先卸载原版 Clevo Control Center。** 两者操作的是同一套 EC/ACPI/DCHU
> 接口，不能同时运行。原版 Control Center 的卸载程序还可能一并移除 AcpiBridge/DCHU 驱动组件，因此 COC 在首次
> 安装时会自动检查必需组件并修复缺失项。

1. 在 Windows“设置 → 应用”中卸载原版 **Control Center**（包括其 UWP 组件）。卸载程序提示或系统要求时重启电脑。
   仍需使用的 BIOS/`ClevoXxx` 固件工具可以保留。
2. 从 [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest) 下载最新安装包并运行。
   FluentSetup 会在缺少 .NET 11 Desktop Runtime 时自动下载安装，然后启动本地化的安装助手。
3. 安装助手会检查必需组件，并从随程序提供的 `drivers\` 驱动载荷中恢复缺失部分：
   - **ACPI 桥设备与驱动** — `ACPI\CLV0001`（AcpiBridge）与 `ACPI\CLV0002`（AcpiBridge1），以及位于 Windows
     驱动库中的 `CCDCHUService`。缺失或较旧的匹配驱动会被安装/更新，严格更旧的残留驱动包会被移除。
   - **DCHU 接口** — 程序自带的 `DCHU\InsydeDCHU.dll`，缺失时从驱动载荷中恢复。
   - **PawnIO** — 缺失时安装、较旧时更新、已是最新时跳过（`IntelMSR`、`IntelPCHThermal`、`IntelOOBMSM`
     模块已随程序提供）。
   如果安装助手提示需要重启，请重启 Windows 以完成驱动安装。
4. 安装完成后打开程序。若仍有必需组件缺失，概览页会显示警告条，**设置 → 驱动与依赖** 中会列出缺失项；
   点击 **运行安装助手** 即可修复。

## 功能

- **概览与控制** — 响应式 CPU、GPU、主板/电池与内存/硬盘遥测，集成性能模式、联动风扇规则、Windows 电源模式、
  显卡切换（显示适配器状态）、系统开关以及显示/音频控制；硬件不支持的行会自动隐藏。
- **内存与 NPU** — 读取内存已安装条数、类型（DDR4/DDR5）与频率（MT/s），并通过 NPU 设备 LUID 与 Windows
  GPU Engine 计数器读取 Intel NPU 使用率。
- **PawnIO 优先遥测** — CPU 温度与 RAPL 封装功耗通过已签名的 PawnIO `IntelMSR` 模块读取，PCH 温度使用
  `IntelPCHThermal` 并带 `IntelOOBMSM` PMT 回退，仅在固件要求时读取 EC。
- **散热与功耗** — 按性能模式记忆的风扇模式、使用 PawnIO/系统温度的主动风扇调度器、10 点 PCHIP 风扇曲线
  （恢复默认对应 CC 默认表）以及固件支持时的 PL1/PL2 限制。
- **显卡切换** — 显示固件报告的模式（核显、MSHybrid、动态、独显），应用后提示重启。
- **系统开关** — 触摸板（Windows 精确式触摸板，Ctrl+Win+F24）、摄像头（DCHU 命令 34 及保存状态）、
  飞行模式（Windows 无线电管理 COM）、Win/Fn 键锁，以及 Caps/Num/Scroll Lock 开关。
- **显示与音频** — 无级蓝光过滤、亮度、音量、静音，OSD 支持透明度（默认 50%）和显示时长（1–5 秒整数，默认 2 秒）。
- **Fn 快捷键** — 可选开启的原生 `OutLog`（`PowerBIOSServer_Out`、`Arg001^`）监听：F3 性能模式循环、F6 麦克风静音、
  F9 触摸板、F10 关闭内屏/唤醒、F11 飞行模式、亮度与键盘背光事件。Fn 快捷键页面左右分栏展示固件映射与最近事件。
  Fn 映射由 EC 固件定义，Control Center 未提供通用重映射接口。
- **灯光** — 逐键或多区 RGB 灯效与无字符键帽全键盘预览；单键键盘支持点击/拖动键帽绘制 120 颗 LED 自定义颜色
  （通过 HID 写入）。光条带 12 段预览，仅支持固件预设 7 色。键盘休眠计时器遵循 CC 语义（默认 30 秒，时/分/秒）。
  光条没有独立的固件休眠计时器。
- **电池** — 大尺寸电池图标、容量详情、充放电功率与充电模式（100%、推荐 70–80%、自定义），写入后回读校验。
- **系统信息** — 点击标题栏型号徽标查看 BIOS、EC 固件、序列号、UUID 与 ACPI 桥信息。
- **设置** — 三种语言、主题、启动行为、仅以管理员身份自启动、OSD 选项、CC 屏蔽以及导入并清理旧 Control Center 配置。
- **驱动与安装助手** — 本地化的 GUI 安装助手用于检查与修复 PawnIO、AcpiBridge/CCDCHUService 与 DCHU 组件；
  驱动载荷直接存放在仓库的 `drivers\` 目录，程序自带 `DCHU\InsydeDCHU.dll`。

## 兼容性与范围

面向具有 Insyde ACPI 桥（`ACPI\CLV0001`、`ACPI\CLV0002` 与 `InsydeDCHU.dll`）的蓝天笔记本。机型、固件和 EC
差异通过能力探测处理，无法确认的功能一律隐藏。Flexikey 宏与 CPU/GPU 超频有意不实现。

## 下载

从 [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest) 下载最新安装包。
请先卸载原版 Control Center，再运行安装包。FluentSetup 安装包会在缺少 .NET 11 Desktop Runtime 时自动下载安装，
运行安装助手（组件检查以及 PawnIO、AcpiBridge 的安装/更新/跳过），并注册管理员登录任务。

## 编译

所有编译工具都以便携方式存放在工作目录的 `.tools\` 中，不会往系统安装任何编译环境。驱动载荷已直接包含在仓库的
`drivers\` 目录中，无需手动下载。

```text
ClevoOpenControl.slnx         解决方案（Core、WPF 主程序、安装助手、Probe）
ClevoOpenControl.Core\        模型、硬件协议、遥测与系统服务（不依赖 WPF）
ClevoOpenControl\             WPF 主程序（视图、控件、弹窗、托盘、OSD）
ClevoOpenControl.SetupHelper\ 本地化 GUI 安装助手
ClevoOpenControl.Probe\       只读能力与遥测探测命令行工具（支持 --json）
drivers\                      PawnIO 安装包、AcpiBridge/AcpiBridge1 驱动包、私有 InsydeDCHU.dll
installer\                    FluentSetup 工程
scripts\                      一键环境与构建脚本
```

代码结构参考 Lenovo Legion Toolkit：硬件与系统逻辑放在不引用 WPF 的 `ClevoOpenControl.Core` 中，WPF 工程只负责
界面组合、控件与弹窗；`HardwareService`、`FanController`、`CcShieldGuard` 等服务通过构造函数接收设置服务，
而不是直接访问界面组合根。

一条命令下载便携版 .NET 11 SDK 与 FluentSetup CLI 到 `.tools\`，并构建主程序与安装包：

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

也可以分步执行：

```powershell
# 下载便携版 .NET 11 SDK 与 FluentSetup CLI 到 .tools\（可随时删除）
.\scripts\setup-env.ps1

# 发布主程序与安装助手，并生成 installer\dist\ClevoOpenControl-<版本>-Setup.exe
.\scripts\build.ps1 -Installer
```

本地工具链缺失时，`scripts\build.ps1 -Installer` 会自动调用 `setup-env.ps1` 完成下载。
`scripts\fetch-deps.ps1` 仅用于在升级驱动版本时从本机 OEM 包刷新 `drivers\` 目录。
要求：Windows 10 1809+ / Windows 11 x64 以及 PowerShell 5.1+，无需系统安装 .NET SDK。

仅预览界面时：

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

安全模式不加载硬件 DLL，也不写入任何硬件设置。版本格式：`0.0.0.14 <8 位提交哈希>`。

## 第三方组件

以下组件均使用当前最新稳定版，许可证详情见 [NOTICE.md](NOTICE.md)。

| 组件 | 版本 | 许可证 | 用途 |
|---|---|---|---|
| .NET SDK / .NET 11 Desktop Runtime | 11.0.101 / 11.0.x | MIT | 运行时与编译工具链 |
| WPF UI | 4.3.0 | MIT | Fluent 控件、主题与弹窗 |
| Octokit | 14.0.0 | MIT | GitHub Releases 更新检查 |
| NAudio.Wasapi | 22.0.0 | MIT | Windows 音量与静音控制 |
| TaskScheduler | 2.12.2 | MIT | 管理员登录自启动任务 |
| System.Management | 11.0.1 | MIT | WMI 硬件与驱动查询 |
| FluentSetup | 1.6.1 | MIT | 安装包构建与引导程序 |
| PawnIO + PawnIO.Modules | 2.2.0 + 已签名模块 | LGPL-2.1-or-later | MSR/PCH 遥测与 CPU 功耗 |
| OEM AcpiBridge / AcpiBridge1 / DCHU 驱动包 | 1.0.0.9 / 7.0.67.0 | OEM | ACPI 桥与 DCHU 驱动载荷 |

## 日志与清理

应用日志位于 `%LOCALAPPDATA%\ClevoOpenControl\logs\app.log`，安装助手日志位于
`%LOCALAPPDATA%\ClevoOpenControl\logs\setup-helper.log`；设置页的 **打开日志目录** 按钮可直接打开该目录。

导入并清理会优先走 Control Center 自身的卸载路径：UWP/AppX 包（`CLEVOCO.*`）、经典 MSI / InstallShield 包、
残留服务（如 `HKClipSvc`，保留驱动库中的 `CCDCHUService`）、安装目录、开始菜单/桌面快捷方式、
`%ProgramFiles(x86)%\Hotkey`、`clevomof.dll`、启动项以及不支持的 Flexikey/CPU 超频/GPU 超频配置。如果 Control
Center 的 MSI 缓存包已经不存在（msiexec 退出码 1605/1612），会直接清除孤立的 Windows Installer 注册信息。

## 警告

- EC/ACPI 写入可能导致笔记本不稳定。请仅在自己拥有的硬件上使用应用显示的功能；风扇曲线、显卡切换、
  充电阈值和驱动更新风险自负。
- 请先卸载原版 Control Center 再安装 COC，不要同时运行两者；设置中的 CC 屏蔽与导入并清理功能可作为额外保护。
- 卸载原版 Control Center 可能一并移除其 AcpiBridge/DCHU 驱动组件；安装助手会在首次安装和手动运行时检查并恢复，
  `CCDCHUService` 属于 Windows 驱动库中的 AcpiBridge 驱动包，会保留以维持 ACPI 桥。
- 显卡切换、驱动安装与清理可能需要重启，任何重启都会先弹出确认。

## 赞赏

如果 Clevo Open Control 对你有帮助，欢迎扫描下方二维码支持作者：

![赞赏二维码](ClevoOpenControl/Assets/Donate/donate.png)

- 欢迎通过 GitHub Issues 反馈问题或提供硬件能力信息。

## 许可证

本项目采用 GNU General Public License v3.0 或更高版本授权，详见 [LICENSE](LICENSE) 与 [NOTICE.md](NOTICE.md)。
