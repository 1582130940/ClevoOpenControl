# Clevo Open Control

[English](README.md) | 简体中文

一个面向配备 Insyde ACPI 桥的蓝天（Clevo）笔记本的独立开源控制面板。使用 .NET 11 与 WPF UI 构建，
操作与蓝天 Control Center 相同的 EC/ACPI 接口，所有硬件功能均经过能力探测后才显示。

> **免责声明** — Clevo Open Control 与蓝天（Clevo）、Insyde、Intel、NVIDIA 或任何笔记本 OEM 厂商均无关联，
> 也未获得其认可、赞助或授权。所有产品名称与商标归各自所有者所有。本项目通过分析本机安装的 Control Center
> 组件实现，属社区项目，使用风险自负。

## 功能

- **概览与控制** — 响应式 CPU、GPU、主板/电池与内存/硬盘遥测，集成性能模式、联动风扇规则、Windows 电源模式、
  显卡切换（显示当前适配器状态）、系统开关以及显示/音频控制；硬件不支持的行会自动隐藏。
- **PawnIO 优先遥测** — CPU 温度与 RAPL 封装功耗通过已签名的 PawnIO `IntelMSR` 模块读取，PCH 温度使用
  `IntelPCHThermal` 并带 `IntelOOBMSM` PMT 回退，仅在固件要求时读取 EC。
- **散热与功耗** — 按性能模式记忆的风扇模式（自动、最大、静音、Turbo、自定义）、可选主动风扇调度器（使用
  PawnIO/系统温度而非反复读 EC）、10 点 PCHIP 风扇曲线，以及固件支持时的 PL1/PL2 限制。
- **显卡切换** — 显示固件报告的模式（核显、MSHybrid、动态、独显），需确认后应用并重启。
- **系统开关** — 触摸板（Windows 精确式触摸板，Ctrl+Win+F24，不修改注册表）、摄像头（DCHU 命令 34 及保存状态）、
  飞行模式（Windows 无线电管理 COM）、Win 键锁、Fn 键锁，以及 Caps/Num/Scroll Lock 开关。
- **显示与音频** — 无级蓝光过滤、亮度、音量与静音控制；OSD 支持透明度设置（默认 50%）。
- **Fn 快捷键** — 原生读取蓝天 `OutLog` 热键事件：F3 性能模式循环、F6 麦克风静音、F9 触摸板、F10 关闭内屏并
  处理唤醒、F11 飞行模式，以及亮度/键盘背光事件。Fn Keys 页面展示固件定义的映射和实时事件。Fn 映射由
  固件/EC 决定，Control Center 未提供通用 Fn 重映射接口。
- **灯光** — 逐键或多区 RGB 键盘控制，带无字符键帽动画预览；固件支持时提供 CC 风格的 12 段光条预览。
- **电池** — 容量详情、充放电功率与充电模式（100%、推荐 70–80%、自定义），写入后回读校验。
- **系统信息** — 点击标题栏中的型号徽标可查看 BIOS、EC 固件、SMBIOS 序列号、UUID、主板、CPU/GPU、ACPI 桥与驱动信息。
- **设置** — 三种语言、主题、启动行为、仅管理员自启动、OSD 透明度、CC 屏蔽、导入并清理旧 Control Center 配置、
  驱动安装状态。
- **更新与关于** — GitHub Releases 检查、内置更新日志、项目链接与赞赏二维码弹窗。

## 兼容性与范围

面向具有 Insyde ACPI 桥（`ACPI\CLV0001`、`ACPI\CLV0002` 与 `InsydeDCHU.dll`）的蓝天笔记本。两个桥接设备
均会在设置页显示。机型、固件和 EC 差异通过能力探测处理，无法确认的功能一律隐藏。不支持非 Insyde 蓝天/其他 EC 机型。

`InsydeDCHU.dll` 在运行时从已安装的 `CCDCHUService` 包或 Control Center 的 DCHU 目录解析，不随程序打包。
Flexikey 宏与 CPU/GPU 超频有意不实现。

## 下载

从 [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest) 下载最新安装包。

FluentSetup 安装包会在需要时内置 .NET 11 Desktop Runtime，并安装设置助手：检测/安装/更新/跳过 PawnIO，
仅更新匹配的 AcpiBridge 驱动、移除严格更旧的同款驱动包，并注册管理员登录任务。

## 编译

所有编译工具均保存在工作目录中并被 git 忽略（也可以使用系统已安装的 .NET 11 SDK）。目录结构：

```text
ClevoOpenControl\            主程序
ClevoOpenControl.SetupHelper\ 安装设置助手
installer\                   FluentSetup 工程
scripts\                     构建与依赖脚本
```

```powershell
# 可选：下载 PawnIO 安装包并将本机 AcpiBridge 驱动载荷复制到 installer\payload\drivers
.\scripts\fetch-deps.ps1

# 发布主程序与设置助手到 publish\app（优先使用 .tools\dotnet，否则使用 PATH 中的 dotnet）
.\scripts\build.ps1

# 构建安装包（需要 FluentSetup CLI）
fsetup build .\installer\fluentsetup.json -D Version=0.0.0.8 -D PawnIOVersion=2.2.0.0
```

要求：Windows 10 1809+ / Windows 11 x64 以及 .NET 11 SDK。仅预览界面时：

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

安全模式不加载硬件 DLL，也不写入任何硬件设置。版本格式：`0.0.0.8 <8 位提交哈希>`。

## 警告

- EC/ACPI 写入可能导致笔记本不稳定。请仅在自己拥有的硬件上使用应用显示的功能；风扇曲线、显卡切换、
  充电阈值和驱动更新风险自负。
- 请勿同时运行 Clevo Open Control 与 Control Center；可启用 CC 屏蔽或使用导入并清理功能。
- `CCDCHUService` 属于 AcpiBridge 驱动包，屏蔽与清理会有意保留它，以保证 `InsydeDCHU.dll` 正常工作。
- 显卡切换与清理可能需要重启，任何重启都会先弹出确认。

## 赞赏

如果 Clevo Open Control 对你有帮助，欢迎扫描下方二维码支持作者：

![赞赏二维码](ClevoOpenControl/Assets/Donate/donate.png)

- GitHub Sponsors：<https://github.com/sponsors/1582130940>
- 欢迎通过 GitHub Issues 反馈问题或提供硬件能力信息。

## 许可证

本项目采用 GNU General Public License v3.0 或更高版本授权，详见 [LICENSE](LICENSE) 与 [NOTICE.md](NOTICE.md)
（第三方组件说明）。
