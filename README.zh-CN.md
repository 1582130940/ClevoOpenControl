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

Clevo Open Control 是一个面向配备 Insyde ACPI 桥的蓝天笔记本的独立开源控制面板，使用 .NET 11 与 WPF UI 构建，
操作与蓝天 Control Center 相同的 EC/ACPI 接口，所有硬件功能均经过能力探测后才显示。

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
- **电池** — 容量详情、充放电功率与充电模式（100%、推荐 70–80%、自定义），写入后回读校验。
- **系统信息** — 点击标题栏型号徽标查看 BIOS、EC 固件、序列号、UUID 与 ACPI 桥信息。
- **设置** — 三种语言、主题、启动行为、仅以管理员身份自启动、OSD 选项、CC 屏蔽以及导入并清理旧 Control Center 配置。
- **驱动与安装助手** — 本地化的 GUI 安装助手用于管理 PawnIO 与 AcpiBridge；程序自带 `DCHU\InsydeDCHU.dll`，
  清理后无需保留 Control Center 目录。
- **更新与关于** — GitHub Releases 检查、内置更新日志、项目链接与赞赏二维码弹窗。

## 兼容性与范围

面向具有 Insyde ACPI 桥（`ACPI\CLV0001`、`ACPI\CLV0002` 与 `InsydeDCHU.dll`）的蓝天笔记本。机型、固件和 EC
差异通过能力探测处理，无法确认的功能一律隐藏。Flexikey 宏与 CPU/GPU 超频有意不实现。

## 下载

从 [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest) 下载最新安装包。FluentSetup
安装包会在缺少 .NET 11 Desktop Runtime 时自动下载安装，并运行安装助手：检测/安装/更新/跳过 PawnIO，仅更新匹配的
AcpiBridge 驱动、移除严格更旧的同款驱动包，并注册管理员登录任务。

## 编译

编译工具可放在工作目录中（已被 git 忽略），也可以使用系统已安装的 .NET 11 SDK。

```text
ClevoOpenControl\             主程序
ClevoOpenControl.SetupHelper\ 本地化 GUI 安装助手
installer\                    FluentSetup 工程
scripts\                      构建与依赖脚本
```

```powershell
# 可选：下载 PawnIO 安装包、复制 AcpiBridge 驱动载荷，并将 InsydeDCHU.dll 复制到 installer\payload\drivers
.\scripts\fetch-deps.ps1

# 发布主程序与设置助手到 publish\app（优先使用 .tools\dotnet，否则使用 PATH 中的 dotnet）
.\scripts\build.ps1

# 构建安装包（需要 FluentSetup CLI）
fsetup build .\installer\fluentsetup.json -D Version=0.0.0.10 -D PawnIOVersion=2.2.0.0
```

要求：Windows 10 1809+ / Windows 11 x64 以及 .NET 11 SDK。仅预览界面时：

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

安全模式不加载硬件 DLL，也不写入任何硬件设置。版本格式：`0.0.0.10 <8 位提交哈希>`。

## 警告

- EC/ACPI 写入可能导致笔记本不稳定。请仅在自己拥有的硬件上使用应用显示的功能；风扇曲线、显卡切换、
  充电阈值和驱动更新风险自负。
- 请勿同时运行 Clevo Open Control 与 Control Center；可启用 CC 屏蔽或使用导入并清理功能。
- `CCDCHUService` 属于 Windows 驱动库中的 AcpiBridge 驱动包，会保留以维持 ACPI 桥；清理后不需要
  Control Center 文件与 AppX 包。
- 显卡切换与清理可能需要重启，任何重启都会先弹出确认。

## 赞赏

如果 Clevo Open Control 对你有帮助，欢迎扫描下方二维码支持作者：

![赞赏二维码](ClevoOpenControl/Assets/Donate/donate.png)

- GitHub Sponsors：<https://github.com/sponsors/1582130940>
- 欢迎通过 GitHub Issues 反馈问题或提供硬件能力信息。

## 许可证

本项目采用 GNU General Public License v3.0 或更高版本授权，详见 [LICENSE](LICENSE) 与 [NOTICE.md](NOTICE.md)。
