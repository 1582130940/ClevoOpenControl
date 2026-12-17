<div align="center">
  <img height="128" src="assets/logo.png" alt="Clevo Open Control 图标">

  # Clevo Open Control

  [![最新版本](https://img.shields.io/github/v/release/1582130940/ClevoOpenControl?logo=github&logoColor=white&color=blue&label=version)](https://github.com/1582130940/ClevoOpenControl/releases/latest)
  [![更新日期](https://img.shields.io/github/release-date/1582130940/ClevoOpenControl?logo=github&logoColor=white&label=updated)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![下载次数](https://img.shields.io/github/downloads/1582130940/ClevoOpenControl/total?color=brightgreen)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![许可证](https://img.shields.io/github/license/1582130940/ClevoOpenControl?color=informational&logo=gnu&logoColor=white&label=license)](LICENSE)
  <br>
  [![平台](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D6?logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  [![目标框架](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
  [![架构](https://img.shields.io/badge/Arch-x64-informational?logo=intel&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  <br>
  [English](README.md) | 简体中文
</div>

> [!IMPORTANT]
> Clevo Open Control（简称 COC）是一个独立的社区项目，与蓝天（Clevo）、Insyde、Intel、NVIDIA 或任何笔记本 OEM
> 厂商均无关联，也未获得其认可、赞助或授权。所有产品名称、商标、驱动与二进制载荷均归各自所有者所有，使用风险自负。

Clevo Open Control（中文名：蓝天开放控制中心）是一个面向蓝天笔记本的独立开源控制面板，使用 .NET 11 与 WPF UI
构建，通过与原版 Control Center 相同的 EC/ACPI/DCHU 接口控制硬件，所有功能均经过能力探测后才显示。

## 截图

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
- [安装教程](#安装教程)
- [功能](#功能)
- [各页面说明与注意事项](#各页面说明与注意事项)
- [兼容性与范围](#兼容性与范围)
- [下载](#下载)
- [编译](#编译)
- [致谢与参考项目](#致谢与参考项目)
- [第三方组件与二进制声明](#第三方组件与二进制声明)
- [日志与清理](#日志与清理)
- [警告](#警告)
- [赞赏](#赞赏)
- [许可证](#许可证)

## 安装教程

> [!WARNING]
> **安装 Clevo Open Control（COC）前，请先卸载原版 Clevo Control Center 以及配套的 Fn hotkeys and OSD（FnKeyPack）。**
> 它们与 COC 操作同一套 EC/ACPI/DCHU 接口，不能同时运行。原版卸载程序还可能一并移除 AcpiBridge/DCHU 驱动组件，
> 因此 COC 在首次安装时会自动检查必需组件并修复缺失项。

1. 在 Windows“设置 → 应用”中卸载原版 **Control Center**（包括其 UWP 组件）以及 **Fn hotkeys and OSD**
   （包名 `CLEVOCO.FnhotkeysandOSD`，即 FnKeyPack）。COC 会同时取代 Control Center 的控制功能与 Fn hotkeys and OSD
   的 Fn 热键及 OSD 功能。卸载程序提示或系统要求时重启电脑；仍需使用的 BIOS/`ClevoXxx` 固件工具可以保留。
2. 从 [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest) 下载最新安装包并运行。
   FluentSetup 会在缺少 .NET 11 Desktop Runtime 时自动下载安装，然后启动本地化安装助手。
3. 安装助手会检查必需组件，并从随程序提供的 `drivers\` 驱动载荷中恢复缺失部分：
   - **ACPI 桥设备与驱动** — `ACPI\CLV0001`（AcpiBridge）与 `ACPI\CLV0002`（AcpiBridge1），以及 Windows 驱动库
     中的 `CCDCHUService`。缺失或较旧的匹配驱动会被安装/更新，严格更旧的残留包会被移除。
   - **DCHU 接口** — 程序自带的 `DCHU\InsydeDCHU.dll`，缺失时从驱动载荷恢复。
   - **PawnIO** — 缺失时安装、较旧时更新、已是最新时跳过（已随程序附带签名的 `IntelMSR`、`IntelPCHThermal`、
     `IntelOOBMSM`、`SmbusI801` 模块）。
   如果安装助手提示需要重启，请重启 Windows。
4. 首次启动会显示使用须知，说明直接读写 ACPI/EC 与硬件设置的风险及赞赏支持作者；勾选确认并点击
   **同意并继续** 后进入主界面，选择 **不同意并退出** 或直接关闭窗口会退出程序。
5. 若仍有必需组件缺失，概览页会显示警告条，**设置 → 驱动与依赖** 会列出缺失项；点击
   **运行安装助手** 即可修复。

## 功能

- **概览与控制** — 响应式 CPU（含实时电压）、GPU（含核心与显存频率）、主板/电池、内存/硬盘遥测，集成按固件能力
  显示的性能模式、联动风扇规则、Windows 电源模式、显卡切换及适配器状态、Fn/Win 交换、Win/Fn 锁、独立的
  Caps/Num/Scroll 锁定键状态行以及显示/音频控制；硬件不支持的项目自动隐藏，托盘菜单与性能模式选择共用固件声明的
  模式列表。遥测、性能模式与控制卡片随窗口宽度自动在 1–4 列间重排。检测到 Control Center 进程仍在运行时，概览页和标题栏会显示警示提示。
- **自适应布局** — 全部功能页面使用统一的响应式卡片布局：窗口宽度变化时自动切换列数（最多 4 列），主卡片按需
  跨列，普通卡片按自然高度填入最短列。概览页默认宽度保持原布局（四张遥测卡片同行等高、性能模式三张一行，
  下方显卡切换与显示声音在左列、系统开关与锁定键在右列）；最大化时显卡切换移入上一排与性能模式、默认风扇规则、
  Windows 电源模式组成一行四张，其余三张卡片（显示与声音、系统开关、锁定键）在下方等宽排列。页面边距统一为
  20/14、卡片间距 12（横纵一致）、卡片内边距 14/12，移除固定 1000 像素内容宽度限制。
- **温度** — 独立侧栏页面（位于性能与灯光之间）：处理器封装与各物理核心温度、显卡核心与显存温度、全部已安装内存
  模块温度、全部内置硬盘温度以及 PCH 温度；无传感器或无法读取时显示 N/A。页面采用自适应多列卡片布局：按窗口宽度
  自动切换 1–4 列，处理器卡片跨两列，其余卡片按自然高度填充最短列；核心随卡片宽度自动以 2 / 3 / 4 对并排，
  封装温度始终与第一列核心数值对齐。窗口最大化时通过增加列数而不是拉宽卡片来铺满空间，减少留白和超宽行。底部提供
  可开关的温度与风扇趋势图（CPU/GPU 温度、CPU/GPU 风扇转速，最近 15 分钟 / 1 小时 / 3 小时）。
- **补充传感器（LibreHardwareMonitor）** — 仅启用 GPU 传感器组，通过 NVAPI 读取显卡显存结温（VRAM Junction，
  多数笔记本显卡通过 nvidia-smi 读不到）并作为 nvidia-smi 缺失项的回退；对显卡与其他硬件仍以本项目的 PawnIO /
  DCHU / 原生读取为主，不重复采样 CPU 与主板。
- **散热控制** — 独立侧栏页面：按性能模式记忆的风扇模式、寂静模式、涡轮风扇开关、风扇转速补偿、可选低延迟主动风扇
  调度器，以及 10 点 PCHIP 风扇曲线（EC 风扇表固定为 10 级，不能增加点数）。风扇转速补偿默认关闭（0%），需手动开启后才能调整。自定义曲线按性能模式与风扇分别保存，仅在
  “自定义”风扇模式下可编辑；**恢复默认载入内置平滑 10 点模板**（35–90°C，20–100%，参考 Clevo 上游风扇曲线优化）。
  最大 / MAX-Q 模式在 EC 忽略模式位时通过 PK04(1)/0xC1 占空比通道保证满载，并在切回自动、退出或休眠恢复时
  恢复固件自动控制。页面同样采用自适应多列卡片布局：风扇曲线卡片跨两列，模式与开关卡片自动排列在剩余列中；
  窄窗口下曲线占满整行、开关卡片在下方两列排列，最大化时自动增加列数并保持卡片自然宽度。
- **性能** — 独立侧栏页面，采用自适应卡片布局（默认两列，较宽与最大化窗口自动扩展为三至四列）：当前功耗、CC 保存值、
  CPU 功耗特性、设置功耗限制、Windows 功能与 GPU 功耗上限各自保持自然高度并填入最短列，不会因同行卡片拉伸而留出
  大块空白：优先显示 MSR 0x610/RAPL
  当前生效的功耗限制、PL1/PL2 时间窗口、实时 CPU 封装功耗、GPU 功耗与 CPU + GPU 合计；再显示 Control Center 保存值
  （DCHU）与 BIOS 默认值，PL 时间按 PL1/PL2 分别显示，未配置项为 N/A；设置区可编辑 PL1/PL2 与 PL1 时间并写明有效范围
  （1–330 W，PL1 时间 1–128 秒），PL2 时间未由 DCHU 单独提供；同时提供 CPU SpeedStep、Speed Shift EPP（0–100）、
  NVIDIA 显卡整卡功耗上限（读取实时上限、默认值与 Dynamic Boost 余量，可调范围来自显卡固件并直接显示在卡片说明中）。
  “Windows 功能”卡片集中放置系统级开关：硬件加速 GPU 计划（HAGS，写入 `HwSchMode`，更改后重启生效）与处理器核心
  解除停泊（插电时通过 Windows 电源计划将“最少不停泊核心”设为 100%），两者按能力分别显示。底部提供可开关的功耗趋势
  图（CPU/GPU 功耗，悬停可读取时间与各曲线数值，在图表上拖拽可框选时间范围放大，点击“重置缩放”按钮或双击恢复完整范围）。
- **PawnIO 优先遥测** — CPU 温度与 RAPL 封装功耗通过签名 PawnIO `IntelMSR` 模块读取；PCH 温度使用
  `IntelPCHThermal` 并带 `IntelOOBMSM` PMT 回退；硬盘温度走原生 NVMe SMART（WMI/SMART 回退）；DDR5 内存温度
  通过签名 PawnIO `SmbusI801` 模块读取 SPD5118；仅在固件要求时读取 EC。采样间隔可在设置页选择 1 / 2 / 3 / 5 秒（默认 2 秒）；
  混合显卡处于 D3 休眠或已停用时通过 CfgMgr32 `DEVPKEY_Device_PowerData` 无唤醒检测，并暂停 nvidia-smi、NVAPI 与
  自定义风扇调度的显卡温度轮询，避免周期性唤醒独显；概览页显卡卡片会标注“D3 休眠”。
- **灯光** — 支持单键 RGB（HID PID 8910）、多区 RGB（3/4/6 区），以及旧款 DCHU 命令 103 RGB/15 色键盘
  （单区 KB 类型 1/6/22/38、三区类型 2），支持 `CLEVO_GET` WMI `SetKBLED` 回退。灯光修改即时生效；键盘与光条
  速度、亮度默认 2，带随机颜色的灯效默认随机。单键 RGB 支持逐键闪烁（自定义矩阵或每键随机颜色），按键波纹与
  淡入淡出通过键盘钩子驱动；预览与硬件闪烁帧同步，键盘/光条休眠或窗口最小化时暂停预览动画，光条休眠跟随键盘休眠
  计时器。灯效按钮使用与效果含义一致的图标；键盘和光条均有 **恢复默认**；键盘颜色选择器直接内嵌在页面内（HSV 色域、
  色相条、16 色预设色板与 R/G/B/HEX 输入），分区键盘选中分区后在原处编辑该分区颜色，不再弹出取色窗口；当前效果
  不支持自定义颜色（波浪、随机、扫描、贪吃蛇，以及呼吸/闪烁/按键波纹/淡入淡出的随机颜色模式或旧款固定灯效）时，
  内嵌色板会置灰禁用。键盘与光条预览下方显示当前效果、亮度、速度、颜色或分区数的配置摘要。光条带 12 段预览并
  支持 7 种固件预设色。预览与 OSD 动画遵循 Windows“显示动画”系统设置。
- **键盘硬件** — 取代原版 Fn hotkeys and OSD 的 Fn 热键与 OSD 功能；Fn 锁、Win 锁、Fn/Win 交换、
  Caps/Num/Scroll 锁定键状态；Fn 页面从固件读取 EC 版本与 Fn 锁状态，并列出当前固件对应的 Fn 快捷键定义
  （Fn 按键无法重映射）。应用监听固件 Fn 热键事件并同步显示 OSD（性能模式、
  触摸板、Fn 锁与键盘背光）；亮度、音量、静音与飞行模式使用 Windows 原生 OSD，不再重复绘制。
- **显示与音频** — 蓝光滤镜（默认关闭）、亮度、音量、静音以及可调透明度（默认 50%）和显示时长（1–5 秒，
  默认 2 秒）的 OSD；概览页亮度、音量滑块实时跟随系统值变化；所有 OSD 通知均带居中的图标徽章。
- **电池** — 大尺寸电池图标、容量详情、充放电功率、电压与充电模式（写入后回读校验）；底部提供可开关的电池趋势图
  （电量与充放电功率）。
- **内存与 NPU** — 已安装/插槽总数（如 2/4）、类型（DDR4/DDR5）、频率（MT/s）以及 Intel NPU 使用率；内存与硬盘
  温度统一在温度页显示。
- **系统信息** — 点击标题栏型号徽标查看 BIOS、EC、序列号、UUID、主板与 ACPI 桥信息。
- **设置** — 三种语言、主题（点击标题栏主题按钮在“跟随系统 → 深色 → 浅色”之间循环切换）、遥测采样间隔（1 / 2 / 3 / 5 秒，默认 2 秒）、启动行为、关闭窗口时是否
  最小化到托盘、任意用户登录时以最高权限启动的自启动任务（描述与创建者随语言本地化）、OSD、CC 屏蔽、导入并清理旧
  Control Center 配置以及日志目录快捷入口；安装助手沿用 COC 保存的主题设置。
- **驱动与安装助手** — 本地化 GUI 安装助手、便携式编译工具链脚本以及内置 OEM 驱动载荷。
- **低占用优化** — 无后台服务、无遥测；原生托盘宿主不再依赖 WinForms；渲染画刷缓存；隐藏/最小化时暂停遥测轮询、
  进入 Windows 效能模式（EcoQoS）并自动回收工作集；托盘菜单直接切换性能模式；日志自动轮转清理。

## 各页面说明与注意事项

> 以下说明吸收了社区同类工具（ColorfulToolkit、p15-control、Lenovo Legion Toolkit）的使用说明组织方式；具体行
> 为与本项目实现保持一致，未经验证的高风险功能（自动修改 PL/GPU 功耗的进程规则、关闭 Hypervisor、NVAPI 帧率
> 上限等）有意不实现。

- **概览 / 遥测** — 实时卡片按机器实际能力与当前能否读取到数值逐行显示，隐藏行不占空白。混合显卡处于 D3 休眠
  时不会为读取遥测而唤醒独显，显卡卡片会标注“D3 休眠”；需要独显实时数据时由系统或应用正常唤醒后恢复。
  显卡切换（混合 / 独显直连 / 仅核显等）需要重启，应用会先确认。关闭窗口默认隐藏到托盘，可在设置中改为直接退出。
- **性能与温度** — PL1/PL2/PL1 时间由 DCHU 写入，PL2 时间未由 DCHU 单独保存因此显示 N/A；读取自 MSR 0x610 的
  实时值取决于固件是否开放 RAPL 与是否被 BIOS 锁定，不可用或未配置时显示 N/A。SpeedStep、EPP 与“处理器核心解除
  停泊”均通过 Windows 电源计划修改，不写 MSR；核心解除停泊仅修改交流供电值（100% / 恢复 4%），不改电池供电值。
  EC 固件在高温下会无视过低的用户风扇曲线强制提速，这属于硬件保护，切换到自动风扇模式可恢复默认策略。
- **灯光与电池** — 键盘取色器与配置摘要所见即所得；蓝光滤镜通过显示 Gamma 校准实现，在显示设置变化、分辨率/刷新率
  切换或系统唤醒后会自动重新应用已保存的强度。电池充电阈值仅在固件支持时显示，写入后会回读校验。
- **趋势图与 Windows 功能** — 悬停趋势图显示不透明读数卡片（时间、曲线名称与数值），不启用模糊或半透明背景以
  节省资源；在图表上拖拽可框选时间范围放大，缩放后可通过趋势卡片标题栏的“重置缩放”按钮（或双击图表）恢复完整
  范围。趋势历史按当前所选时间范围（15 分钟 / 1 小时 / 3 小时）滚动保留，过期样本会从内存和
  `%LOCALAPPDATA%\ClevoOpenControl\trend-history.bin` 中清除，卸载时随用户数据移除，不会上传；应用重启、
  窗口最小化或睡眠恢复后若采样中断超过 35 秒，中断前的旧分段会被丢弃，趋势图只显示最新连续曲线，不会出现
  一节一节的断块。历史文件采用追加式记录流：新样本先在内存中攒够 15 个或 60 秒，再由后台追加约 81 字节的
  小记录（不在遥测线程或 UI 线程写盘）；仅当追加记录超过当前保留窗口约两倍、切换更短时间范围或需要修复时，
  才用临时文件原子替换压缩整份文件，避免周期性重写整个 .bin 造成过高的硬盘写入量。硬件加速 GPU 计划（HAGS）与处理器核心
  解除停泊都在性能页的“Windows 功能”卡片中；HAGS 通过写入 `HwSchMode` 切换并在重启后生效，核心解除停泊只修改 Windows
  电源计划的交流供电值，不会修改 Hypervisor 启动配置。安全模式下不写入任何硬件或系统设置。
- **驱动与卸载** — 需要保留原厂 `AcpiBridge` / `ACPI\CLV0001`、`ACPI\CLV0002` 与 `CCDCHUService`；卸载
  Control Center 时若一并移除，可用安装助手修复。不要与原版 Control Center 或 `Fn hotkeys and OSD` 同时运行。

## 兼容性与范围

Clevo Open Control 面向蓝天（Clevo）笔记本，理论上适用于带有 `ACPI\CLV0001`（AcpiBridge）与 `ACPI\CLV0002`
（AcpiBridge1）ACPI 桥设备的笔记本；旧款仅提供 `CLEVO_GET` ACPI WMI 接口的机型会在存在时作为回退被探测。页面、
开关、风扇模式、性能控制与灯光后端均由能力探测决定，无法确认的项目一律隐藏。Flexikey 宏与超频（电压/倍频调节）
有意不实现。

## 下载

[![下载](https://img.shields.io/badge/Download-Latest%20Installer-success?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl/releases/latest)

从 GitHub Releases 下载最新安装包。请先卸载原版 Control Center 与 Fn hotkeys and OSD，再运行安装包。FluentSetup 会在缺少 .NET 11
Desktop Runtime 时自动下载安装，运行安装助手（组件检查以及 PawnIO、AcpiBridge 的安装/更新/跳过），并注册管理员
登录任务。覆盖安装/更新会保留 `%LOCALAPPDATA%\ClevoOpenControl` 中的设置与所选时间范围内的趋势历史；卸载时一并移除。

## 编译

所有编译工具都以便携方式存放在工作目录的 `.tools\` 中，不会往系统安装任何编译环境。驱动载荷已直接包含在仓库的
`drivers\` 目录中，无需手动下载。

```text
ClevoOpenControl.slnx         解决方案（Core、UI、Views、主程序、安装助手、Probe）
ClevoOpenControl.Core\        模型、硬件协议、遥测与系统服务（不依赖 WPF）
ClevoOpenControl.UI\          共享 WPF 样式资源、控件、弹窗标题栏、OSD、托盘与组合服务
ClevoOpenControl.Views\       功能页面与对话框（概览、散热、性能、灯光、温度、电池、Fn、设置、关于等）
ClevoOpenControl\             WPF 主程序壳（启动入口、主窗口、运行时资源、清单）
ClevoOpenControl.SetupHelper\ 本地化 GUI 安装助手
ClevoOpenControl.Probe\       只读能力与遥测探测命令行工具（支持 --json）
drivers\                      PawnIO 安装包、AcpiBridge/AcpiBridge1 驱动包、私有 InsydeDCHU.dll
installer\                    FluentSetup 工程
scripts\                      一键环境与构建脚本
```

一条命令下载便携版 .NET 11 SDK 与 FluentSetup CLI 到 `.tools\`，并构建主程序与安装包：

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

也可以分步执行：

```powershell
.\scripts\setup-env.ps1                 # 下载便携版 SDK 与 FluentSetup CLI 到 .tools\（可随时删除）
.\scripts\build.ps1 -Installer          # 发布并生成 installer\dist\ClevoOpenControl-<版本>-Setup.exe
```

仅预览界面时：

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

安全模式不加载硬件 DLL，也不写入任何硬件设置。要求：Windows 10 1809+ / Windows 11 x64、PowerShell 5.1+，
无需系统安装 .NET SDK。

## 致谢与参考项目

没有社区项目对这些接口的整理与探索，就不会有 Clevo Open Control：

- **[Lenovo Legion Toolkit (LLT)](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** — UI 结构、
  Fluent 卡片行、导航、服务/客户端拆分、状态圆点样式以及 README 风格参考。
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** — 单键 120-LED 矩阵布局与协议事实。
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** — 旧款 DCHU 命令 103 键盘协议、
  KB 类型识别与 WMI 回退参考。
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** — DCHU 15 色键盘灯效码、风扇偏移/
  涡轮标志与 `CLEVO_GET` WMI 回退参考。
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** — 直接按风扇写入 PK04(1)/0xC1 占空比协议、
  恢复固件自动与风扇控制安全性研究。
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** — 蓝天 ACPI/WMI 接口与灯光参考。
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** — 混合显卡 D3 无唤醒状态检测、遥测采样间隔、
  隐藏到托盘时进入 Windows 效能模式（EcoQoS）等思路参考。
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** — Windows 处理器核心解除停泊、HAGS 开关、蓝光滤镜在
  显示变化后重新应用等思路参考。
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — 以 NuGet 库形式
  引入 `LibreHardwareMonitorLib` 作为补充 GPU 传感器来源（MPL-2.0）。
- **[THRM](https://github.com/TIANLI0/THRM)** — 趋势图悬停读数、不透明提示卡片、拖拽框选时间范围与重置缩放等
  交互参考，以及 history.bin 追加式记录流与定期压缩的落盘策略参考。

## 第三方组件与二进制声明

以下组件均使用当前最新稳定版，完整许可文本见 [NOTICE.md](NOTICE.md)。

| 组件 | 版本 | 许可证 | 用途 |
|---|---|---|---|
| [.NET SDK / .NET 11 Desktop Runtime](https://dotnet.microsoft.com/) | 11.0.101 / 11.0.x | MIT | 运行时与编译工具链 |
| [WPF UI](https://github.com/lepoco/wpfui) | 4.3.0 | MIT | Fluent 控件、主题与弹窗 |
| [NAudio.Wasapi](https://github.com/naudio/NAudio) | 22.0.0 | MIT | Windows 音量与静音控制 |
| [TaskScheduler](https://github.com/dahall/TaskScheduler) | 2.12.2 | MIT | 管理员登录自启动任务 |
| [System.Management](https://learn.microsoft.com/dotnet/api/system.management) | 11.0.1 | MIT | WMI 硬件/驱动查询与 `CLEVO_GET` 回退 |
| [FluentSetup](https://github.com/TIANLI0/FluentSetup) | 1.6.1 | MIT | 安装包构建与引导程序 |
| [PawnIO](https://github.com/namazso/PawnIO) + [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules) | 2.2.0 + 已签名模块 | LGPL-2.1-or-later | MSR/PCH/SMBus 遥测与 CPU 功耗 |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | 补充 GPU 传感器（显存结温等） |
| [Fluent System Icons](https://github.com/microsoft/fluentui-system-icons)（随 WPF UI 提供） | — | MIT | WPF UI `SymbolIcon` 图标字体 |
| [OEM AcpiBridge / AcpiBridge1 / DCHU 驱动包](https://github.com/1582130940/ClevoOpenControl/tree/main/drivers) | 1.0.0.9 / 7.0.67.0 | OEM | ACPI 桥与 DCHU 驱动载荷 |

> [!NOTE]
> **字体说明。** 界面图标优先使用 Windows 11 系统自带的 **Segoe Fluent Icons**（Windows 10 回退到
> **Segoe MDL2 Assets**），不随软件分发字体文件。WPF UI 自带的 **Fluent System Icons** 采用 MIT 许可证随其程序集
> 提供，用于 `SymbolIcon` 图标。

> [!NOTE]
> **二进制载荷声明。** `drivers\AcpiBridge*`、`drivers\DCHU\InsydeDCHU.dll` 与 `drivers\PawnIO_setup.exe` 包含为
> 兼容性与驱动修复而原样分发的厂商/上游二进制文件，其版权与所有权归各自所有者所有，**不属于本项目 GPL 许可范围**。
> PawnIO 安装包适用 PawnIO 许可证，AcpiBridge/DCHU 驱动适用原厂条款。本项目不主张对任何厂商二进制、驱动、固件
> 或商标的所有权。

## 日志与清理

日志位于 `%LOCALAPPDATA%\ClevoOpenControl\logs\app.log` 与 `setup-helper.log`。日志会自动轮转（512 KB / 256 KB，
保留一个 `.1` 备份）、5 秒内的重复日志不再重复写入、超过 30 天的日志会被清理。设置页的 **打开日志目录** 可直接
打开该目录。

导入并清理会优先走 Control Center 与 Fn hotkeys and OSD 自身的卸载路径：UWP/AppX 包（`CLEVOCO.*`，包括
`CLEVOCO.FnhotkeysandOSD`）、经典 MSI/InstallShield 包、
残留服务（如 `HKClipSvc`，保留驱动库中的 `CCDCHUService`）、安装目录、快捷方式、`%ProgramFiles(x86)%\Hotkey`、
`clevomof.dll`、启动项以及不支持的 Flexikey/CPU 超频/GPU 超频配置；msiexec 返回 1605/1612 时会清理孤立的
Windows Installer 注册信息；当不再有任何已注册的 CLEVOCO UWP 包时，还会清理当前用户 `AppData\Local\Packages`
中的残留数据目录。`ProgramData\Packages`、其他用户配置、`WindowsApps` 包目录与 AppRepository 数据库受 ACL 或
Windows 自身管理，不会手动删除，避免权限不足导致清理报错。

## 警告

- EC/ACPI/MSR 写入可能导致笔记本不稳定。请仅在自己拥有的硬件上使用应用显示的功能；风扇曲线、风扇偏移、功耗限制、
  显卡功耗上限、显卡切换、充电阈值和驱动更新风险自负。
- 请先卸载原版 Control Center 与 Fn hotkeys and OSD 再安装 COC，不要同时运行。
- 卸载原版 Control Center 可能一并移除其 AcpiBridge/DCHU 驱动组件；安装助手会在首次安装和手动运行时检查并恢复。
- 显卡切换、驱动安装与清理可能需要重启，任何重启都会先弹出确认。

## 赞赏

如果 Clevo Open Control 对你有帮助，欢迎扫描下方二维码支持作者：

![赞赏二维码](ClevoOpenControl.Views/Assets/Donate/donate.png)

- 欢迎通过 GitHub Issues 反馈问题或提供硬件能力信息。

## 许可证

本项目采用 GNU General Public License v3.0 或更高版本授权，详见 [LICENSE](LICENSE) 与 [NOTICE.md](NOTICE.md)。
随附的第三方二进制文件仍适用其各自许可证。
