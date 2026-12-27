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

Clevo Open Control 是一款适用于 Clevo 笔记本的开源控制面板，使用 .NET 11 与 WinUI 3（Windows App SDK 2.7.2）构建。它使用与原版 Control Center
相同的 EC、ACPI 与 DCHU 接口控制硬件；根据检测到的硬件能力，不可用的控件会隐藏、禁用或变为只读。

## 截图

以下预览使用安全模式下的模拟设备和读数，实际可用的控件取决于机型。除语言特定的托盘和 OSD 截图外，其余界面截图为各语言共用的简体中文截图。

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
   安装程序要求至少存在 `ACPI\CLV0001` 或 `ACPI\CLV0002` 之一；在 DCHU 之前的 AMI/Insyde 机型上，也可能通过旧版 `CLEVO_GET` WMI 接口（`ACPI\PNP0C14\0_0`）识别；没有上述接口的更老蓝天机型，在没有 ACPI 桥设备时会按蓝天 PCI 子系统厂商 ID（`0x1558`）识别。都未检测到或设备枚举失败时，安装会停止并回滚已复制的文件。
   安装包已内置 .NET 11 自包含运行时，无需另外安装 .NET。需要无人值守安装时，可在管理员命令行运行安装包并加上 `/quiet` 或 `/silent`。
3. 安装助手会为每个检测到的 ACPI 桥安装缺失的驱动，或更新较旧的驱动。已正常绑定且版本相同或更高时跳过。
   只有 AcpiBridge1（`ACPI\CLV0002`）需要 `CCDCHUService`。该服务使用原厂驱动包；COC 和 Probe 则使用各自的
   `DCHU\InsydeDCHU.dll`（支持 `SetDCHU_DataEx`）。旧版 `CLEVO_GET` 平台和更老的旧 EC 平台会跳过 AcpiBridge 与 DCHU 步骤，仅检查并按需安装 PawnIO。
   Intel 与 AMD 17h–1Ah 系列处理器共用同一个 PawnIO 驱动。仅在驱动缺失或确认版本较旧时，安装助手才运行完整的
   `PawnIO_setup.exe`。设备可访问但版本记录不可靠时会沿用现有驱动。COC 从自己的 `PawnIO\` 目录加载已签名的模块，
   其他处理器使用 ACPI、EC 或 Windows 回退。
   如提示需要重启，请重启 Windows 后再次检查驱动状态。
4. 首次启动会显示使用须知，说明直接写入 ACPI、EC 与硬件的风险，确认后才会进入应用。若无法保存确认结果，COC 会提示错误并在初始化硬件前退出。
   启动时会复核 ACPI 桥设备与机型信息，检测到硬件变化或 ACPI 设备消失时给出提示。若仍有组件缺失，概览页会显示警告，可在“设置 → 驱动与必备组件”
   中运行安装助手修复。

## 功能

- **概览** — 显示 CPU、GPU、主板与电池、内存与硬盘遥测，以及性能模式、默认风扇规则、Windows 电源模式、显卡切换、
  内屏型号与显示模式、Fn 与 Win 锁、Caps/Num/Scroll 状态和显示与音频控制。不支持的项目自动隐藏；未检测到无线网卡时，
  飞行模式热键与开关会被禁用。托盘菜单与界面共用检测到的性能模式列表。显存频率可切换显示芯片频率或等效频率。
  Control Center 进程仍在运行或 COC 无法核实扫描结果时，概览页会显示警告。
- **自适应布局** — 各页面使用统一的响应式卡片布局，卡片保持自然高度，窗口变宽或最大化时自动增加列数并利用横向
  空间，不会把单张卡片拉成长条。概览页在默认宽度下保持紧凑布局，最大化后显卡切换并入上方一行。
- **温度** — 显示处理器封装、最高核心与可读的各核心温度及 PCH 温度，显卡核心、热点与显存温度（如有），Intel SMBus
  平台的内存模块温度，以及 NVMe 的一个或两个温度传感器。不支持的卡片和 GPU 行会自动隐藏，无法读取的传感器显示 N/A。核心随卡片宽度自动
  分栏，封装温度与数值列对齐。主板卡片在 PCH 温度上方显示固件报告的主板产品名，包括非空的 OEM 占位文本。
  底部趋势图可切换最近 15 分钟、1 小时或 3 小时。
- **显卡活动** — 各显卡模式下显卡切换卡片都会显示 GPU 活动并提供显卡管理入口。窗口可按核显或独显分别查看正在
  使用对应显卡的应用（列表来自 Windows GPU Engine 计数器，有 NVIDIA 驱动时还会合并其进程列表）并关闭应用；
  在混合或动态模式下还可短暂重启独显，让 Windows 将应用迁移到核显、使独显进入低功耗状态。系统外壳进程
  不会被关闭，设备也不会被永久停用。电源状态检测与管理支持 NVIDIA、AMD 与 Intel 显卡；重启需要 Windows 10
  2004 或更高版本、管理员权限、混合或动态模式，且没有显示器连接在独显上。应用列表可按需刷新，也可开启每
  8 秒自动刷新（默认关闭）。
- **散热控制** — 切换到“自定义”后，选择已探测的风扇编辑曲线，也可导入或导出 JSON。十点曲线按性能模式和风扇保存。
  经典四点曲线为全局设置，只能编辑中间两点，首尾两点由固件管理。四点曲线的占空比范围为 0–100%，但主动控制请求的占空比不会低于 20%。
  支持手动控制但没有可写固件表时，软件曲线仅在自定义模式开启主动控制后运行。若风扇表读取不完整，COC 会保留原曲线，
  在读全之前不能编辑或开启主动控制。转速补偿、涡轮、寂静模式和一次性风扇除尘取决于固件支持；
  除尘约运行 60 秒并恢复此前的风扇模式。无法确认最大或 MAX-Q 模式时，可通过
  `0xC1` 请求满速；命令发送成功并不代表已实测到对应转速。如果交还控制失败，请检查风扇并在散热页重试“自动”模式。
  选择风扇模式后会立即发送请求。若某模式仅显示为已保存，请重新选择该项以重试。
  开启主动风扇控制或转速补偿会自动切换到“自定义”。主动控制开关会显示调度程序是否正在运行。
  若固件持续返回零模式位，主动控制可以运行软件曲线，而不写入固件表。
  应用启动、设备重启和唤醒后，只要已保存的自定义配置与控制器状态仍然一致，软件曲线会自动恢复接管。
  只有各路占空比回读都匹配时才显示“软件曲线运行中”。散热页依次显示曲线、最多四路风扇的转速和占空比、功能选项。
  本地曲线缺失或无效时，在散热页选择“从固件读取曲线”；仅支持软件曲线时选择“使用内置曲线”。确认后只修复列出的本地通道，
  不写入风扇表，不启动主动控制。请检查曲线后再应用。
- **性能** — 实时功耗显示可用的 CPU 封装、IA、GT、DRAM、GPU 与 12VHPWR 读数，每行最多四个；总功耗使用 CPU 封装 + GPU。“当前功耗限制”显示在实时功耗下方，并列对比三种来源：DCHU AppSettings 第 6 页缓存的 PL1、PL2 与 PL1 时间；18 号缓冲区报告的是平台值，而非 BIOS 默认值；受支持的 Intel CPU 上 MSR `0x610` 和 `0x601` 显示寄存器限制值。核验已保存的配置不能证明寄存器已更改或实际功耗已变化。
  COC 接受 1–330 W，且要求 PL1 ≤ PL2。PL1 时间以秒为单位输入受支持的数值（例如 `96`），留空则保留已保存的时间。将鼠标悬停在输入框上可查看可用值；灰字提示不会写入。
  PL2 时间和以瓦特为单位的 PL4 峰值限制为只读。GPU 功耗上限卡片显示当前生效上限、可写入的最大上限和默认上限；仅当 NVIDIA 软件请求与当前上限不同时才会显示。驱动未提供可软件写入的功耗上限接口或范围时，该卡片隐藏。
  可用时，Windows 设置包括 HAGS、处理器状态范围、EPP、最高频率、核心休眠和 PCIe ASPM。
- **遥测来源** — CPU 频率由 Windows PDH 计数器估算，未取得的样本不当作零值。Intel CPU 的温度、封装/域功耗、电压与实时限制
  通过签名的 PawnIO `IntelMSR` 读取（含 RAPL 封装/IA/GT/DRAM 能量计数器）；PCH 温度
  使用 `IntelPCHThermal`，以 `IntelOOBMSM` PMT 作为回退；DDR5 内存温度通过 PawnIO `SmbusI801` 读取 SPD5118。
  在 AMD 17h–1Ah 系列 CPU 上，通过签名的 PawnIO `AMDFamily17` 模块以只读方式读取 Tctl/Tdie 温度、封装功耗与
  SVI2 电压，不执行 SMU/PM 表写入；其他 CPU 及不可用的 AMD 传感器回退到 ACPI 热区或 EC 遥测包，无法读取的项目
  保持隐藏。硬盘温度优先读取原生 NVMe SMART（包含报告时可用的第二个传感器）。GPU 遥测优先直接读取 NVIDIA 驱动的 `nvml.dll`，不可用时回退到 `nvidia-smi` 并兼容旧驱动
  字段，所有显卡都会回退到按适配器 LUID 过滤的 Windows GPU 计数器。LibreHardwareMonitor 仅在后台补充缺失的
  CPU、GPU、内存、主板与硬盘字段。NPU 使用率通过 Windows 的神经网络
  GPU Engine 计数器读取，支持 Intel AI Boost 与 AMD NPU；驱动未提供计数器时隐藏该行。混合显卡处于 D3 休眠或
  停用时，不会为了轮询或启动探测而唤醒它，概览页会标注该状态；其名称从 PnP 保留，唤醒后会确认此前延迟的
  NVIDIA 能力。NVIDIA 显存频率会结合最大显存频率与位宽，从驱动提供的半数据速率换算为与 HWiNFO 一致的芯片频率
  和等效频率。采样间隔可选 1、2、3、5 秒，默认 2 秒。
- **灯光** — 白背光仅调节亮度（0–2 或 0–5 档）。旧式单区、三区 RGB 使用 DCHU 命令 103，必要时回退到 `CLEVO_GET` WMI。
  现代 4–6 区键盘使用 44 号包。单键 RGB 和灯条各自需要匹配的 HID 设备，并可分别重置。仅当缓存的开关和时长均有效时，才会显示 RGB 空闲计时器；
  这些缓存只用于判断兼容性，并非计时器的实时读数。支持单键闪烁、按键波纹和淡入淡出。预览采用扁平化键帽与灯段样式，在灯光页可见且窗口活动时播放动态灯效；静态灯效、灯光休眠或 Windows 关闭动画时显示静态帧，且预览不会发送 HID 命令。内嵌取色器提供颜色选择区、色相条、16 色预设和 R/G/B/HEX 输入；灯效不支持调色时，取色器仍显示但不可操作。切回“自定义”时会恢复之前的颜色。支持逐键
  行填充/清除、全部区域填充颜色、四种灯条预设、各灯效的灯条颜色记忆，以及立即熄灭/恢复上次灯光。每个预览下方都会显示摘要，包括当前效果、亮度、速度以及颜色或分区数量。
  灯条色板始终显示，仅“静态”模式允许手动更改颜色。呼吸预览在可见时播放七色明暗动画，窗口不活动或灯光休眠时暂停，且不会周期性发送 HID 命令。
- **其他** — “其他”页集中放置设备的次要信息，并取代原版 Fn hotkeys and OSD 的功能，支持 Fn 锁、Win 锁、
  Fn 与 Win 交换以及 Caps、Num、Scroll 状态。页面将固件读取结果（EC 版本与 Fn 锁状态）和当前设备的固件 Fn
  快捷键定义合并到同一面板；Fn 键无法重映射。性能模式、风扇模式、触摸板、摄像头、Fn 锁与键盘背光使用应用
  OSD，亮度、音量、静音与飞行模式使用 Windows 原生 OSD。
- **显示与音频** — 蓝光滤镜默认关闭，提供亮度、音量与静音控制。OSD 透明度可选 0–100%，默认 50%；显示时长可选
  1–5 秒，默认 2 秒；OSD 定位到当前显示器工作区，并在分辨率或 DPI 变化后重新定位；所有提示都带有居中图标徽章。
- **电池** — 显示电池图标、容量详情、电池健康度（保留超过 100% 的真实读数）、按 Control Center BatteryUtility 阈值判定的状态
  （健康、衰退、需更换）、损耗、循环次数，以及电池固件提供的生产日期、制造商、设备名称、序列号、唯一 ID 与化学类型，
  另显示充放电功率、电压和趋势图。充电保护使用 FlexiCharger 30/31 或已确认的旧式 119/118 通道。
  仅从 17 号缓冲区读到的阈值只供查看。更改和恢复均在原通道核验。若提示仅确认 FlexiCharger 已恢复关闭状态，
  不代表原阈值也已恢复，请刷新后检查。
- **内存与 NPU** — 显示插槽占用、内存类型与频率，以及检测到可用的计算加速器并能够读取时显示 NPU 使用率。
- **系统信息** — 点击标题栏型号徽标查看 BIOS、EC/ME 固件、序列号、UUID、主板与 ACPI 桥信息；点击内屏型号可查看
  EDID 详细信息（型号、尺寸、制造日期、分辨率、像素密度、伽马值、DPMS 与输入）。Windows 版本名称按当前界面语言显示。
- **设置** — 可选择三种界面语言之一，并设置主题、采样间隔、显存频率显示、效率模式和 OSD 选项。可配置启动行为、关闭时最小化到托盘、托盘状态提示和开机自启动任务。
  Control Center 屏蔽、设置导入和清理是相互独立的操作。驱动与必备组件卡片会显示组件状态；“打开驱动目录”打开 COC 随附的 `drivers` 目录，
  而非 Windows 驱动存储。更新检查默认每 24 小时运行一次，发现新版本时会显示非模态横幅和托盘通知。可以更改检查间隔或关闭自动检查，
  这不会禁用“立即检查”或“打开发布页”。还可以设置日志保留时间并打开日志目录。
- **关于** — 显示应用信息、版本、开源仓库、常见问题及 Issues、赞助与更新日志入口，开发者卡片带 GitHub 头像并每日
  刷新资料，附开源声明；赞助按钮打开可扫描的二维码对话框。
- **安装助手** — 提供本地化界面，负责组件检查、驱动安装更新与修复。
- **托盘菜单** — 右键单击托盘图标可切换性能模式、显示窗口或退出。用 ↑/↓ 或 Home/End 移动，按 Enter 或空格执行，
  按 Esc 关闭。读取不到当前模式时不显示勾选标记。
- **后台运行** — 窗口隐藏时暂停完整遥测，托盘提示只读取少量传感器。效率模式默认开启，仅在 COC 隐藏或最小化时
  降低进程优先级、启用 EcoQoS 并以非阻塞方式回收空闲内存；窗口可见或主动温控时保持正常调度。
  遥测不上传，更新检查和关于页只读取 GitHub 公开信息。

## 使用说明

- **开机自启动** — 每次安装或升级只应用一次最终的勾选结果，之后可在设置页更改。COC 会核对高权限登录任务的归属，操作失败时提示。
- **保存设置** — 保存失败时保留原配置，请检查磁盘空间和写入权限。如果提示更改已生效但偏好未保存，请先核对设备当前设置再重试。
- **主动温控** — 每个受控槽位都需要独立曲线。若经典表不包含已探测到的 SYS 风扇，仍可编辑表内曲线，但不能开启主动控制。
  独显全部休眠或停用时，GPU 风扇改用 CPU 温度。若有独显休眠或停用，其他独显仍活动或状态未知，
  或者温度数据过期，COC 会停止主动控制并尝试将控制权交还固件。
- **更新与唤醒** — 只有在核验恢复任务后，COC 才会在更新后保留手动风扇控制。如果新实例启动失败，恢复任务会尝试交还控制权，
  除非之后有新的接管成功（包括手动接管）。只有没有已有风扇选择的全新配置才会初始化为“自动”；升级或修复会保留你的风扇选择和曲线。
  软件曲线会在应用启动、设备重启和唤醒后重新核验并自动恢复。唤醒时会检查实时风扇模式，仅凭缓存的性能配置无法触发性能模式切换。
- **概览与遥测** — 仅显示当前机型支持且可读取的指标，隐藏项不占空间。混合显卡处于 D3 休眠时不会为了读取传感器
  而唤醒显卡，显卡卡片显示“D3 休眠”，系统或应用正常唤醒后恢复。显卡切换需要重启，操作前会先确认。内屏控制不可用时，内屏卡片仍会保留已核实的型号、分辨率和刷新率。若 Windows 仅报告首选模式，COC 会明确标注，而不会将其当作实时读数。
  关闭窗口默认最小化到托盘，可在设置中改为直接退出；从托盘恢复时保留之前的普通或最大化状态。
- **处理器策略** — 使用每类核心的滑条或数值输入框，在当前 Windows 电源计划中分别设置接通电源和使用电池时的 EPP 与最高频率。EPP 越低越偏向性能；
  支持时，0 MHz 表示不限制频率。点击“应用”只保存该区域中修改过的核心类别。每类核心各自保留独立的值、限制和步长。不会写入任何 MSR。
  未检测到电池时，这些编辑器会保留隐藏的电池设置。只有一类核心时显示为“处理器”。物理核心数来自 Windows。
  显示的最高频率是检测到的睿频上限，而不是实时频率；若无法确定上限，该类的频率编辑器会隐藏，EPP 仍可能可用。
  如果动态处理器状态或处理器核心不休眠在接通电源与使用电池时不同，**混合**会同时显示两个值。短横表示混合或自定义设置，首次点击会选择“开启”。
  动态处理器状态会将当前计划的接通电源与电池设置设为 5–100% 或 100–100%。**处理器核心不休眠**会针对所选核心类别，修改所有电源计划中的两种供电设置。
  开启时保持 100% 的逻辑处理器不休眠；关闭时将下限设为 0%，让 Windows 按需休眠处理器。在受支持的混合架构 CPU 上，两类核心拥有独立的开关。
  原有的中间百分比会保留，直到你主动修改。COC 会分别记住每个已核验的开关选择。在相同硬件上，更新或修复后的首次符合条件的启动只会恢复这些类别中被更改的值。
  普通启动和页面刷新不会覆盖 Windows 设置。
- **灯光与电池** — 取色器与配置摘要即时更新；立即熄灭会记住熄灭前的状态，供恢复上次灯光使用。
  键盘和灯条分别判断亮度，亮度为零时对应的“立即熄灭”按钮置灰。灯光编辑失败时，COC 会尝试恢复
  受影响的缓存字段并重发原命令。缓存核验通过不代表实际灯效已恢复，请查看设备。蓝光滤镜使用显示 Gamma
  校准，并会在显示设置、分辨率或刷新率变化以及系统唤醒后重新应用。缺失的电池读数会显示为不可用，而不会显示为零。设计容量与满充容量读数相互独立。
  即使没有健康百分比，循环次数或电池使用年限也可以作为更换提示的依据。
- **趋势图** — 悬停图表时显示时间、曲线名称与数值。在图表上拖拽可框选时间范围放大，点击“重置缩放”按钮或双击图表
  恢复完整范围。历史数据按所选范围保存在本地，过期样本自动清理，卸载时随用户数据删除，不会上传。应用重启、
  最小化或睡眠恢复后若采样中断，只保留最新连续曲线。
- **硬件迁移** — COC 只按已确认的能力调整配置。切换到经典四点表时，会保留各性能模式编辑过的十点曲线；
  切回十点表时恢复原曲线。若修改了转换后的四点曲线，修改只带回原先选用的模式。读取缺失不会清除之前的阈值或风扇表。
  新配置和硬件标识一起保存。
- **驱动与卸载** — 概览页和设置页会提示当前硬件缺少的组件。如需重启，请重启后再次运行安装助手。
  安装助手保留已验证的当前驱动，仅请求 Windows 移除未被使用且版本较旧的匹配驱动包。这不能阻止 Windows Update 以后重新下发驱动。
  不要与原版 Control Center 或 Fn hotkeys and OSD 同时运行。

## 兼容性

Clevo Open Control 需要管理员权限：主程序、安装助手与探测工具均使用 `requireAdministrator` 清单，并拒绝在
非提升令牌下运行。安装程序要求至少检测到一个 Clevo Insyde ACPI 桥（`ACPI\CLV0001` 或 `ACPI\CLV0002`），
或在 DCHU 之前的 AMI/Insyde 机型上检测到旧版 `CLEVO_GET` WMI 接口，或在没有上述接口的更老机型上检测到蓝天 PCI 子系统签名（`0x1558`）。
即使设备 ID 匹配，也不能保证所有功能都可用。能力探测会根据 CPU 厂商、显卡厂商、固件标志和系统策略逐项判断功能，
因此 Intel 专用传感器、NVIDIA 专用功耗控制以及不可用的处理器设置会被隐藏，而不是报错。Flexikey 宏与超频功能尚未实现。

旧版 `CLEVO_GET` WMI 平台支持性能模式、风扇遥测、风扇模式与四点曲线，以及旧式键盘灯光。
既没有 DCHU 也没有 `CLEVO_GET` 的更老蓝天机型使用签名的 PawnIO `LpcACPIEC` 读取处理器/显卡温度、
风扇遥测（最多三个风扇）和自动/最大风扇控制。依赖 DCHU 的功能在两种旧平台上均保持隐藏。

> [!NOTE]
> 0.0.7.x 旧平台支持仅依据协议参考和离线测试实现，尚未在实体老款蓝天机型上验证；如遇到问题，请反馈机型、固件行为和日志。

部分功能依赖本机已安装的驱动与 Windows 版本：Intel 遥测与 AMD 17h–1Ah CPU 遥测需要随安装包提供的 PawnIO 驱动；
NVIDIA 遥测使用驱动中的 `nvml.dll`（回退 `nvidia-smi`），功耗上限优先通过 `nvml.dll` 探测和设置，`nvidia-smi` 用于读取上限并作为回退；AMD GPU 传感器依赖 AMD 显示驱动；NPU 使用率需要
Windows 11 及暴露 ComputeAccelerator 计数器的 NPU 驱动；HAGS 与独显重启需要 Windows 10 2004 或更高版本。
蓝光滤镜使用标准 Windows GDI Gamma 校准，对 Intel、AMD 与 NVIDIA 显卡通用。内置载荷的许可、驱动回退与各厂商差异
见 [docs/PLATFORM.md](docs/PLATFORM.md)。

## 下载

[![下载](https://img.shields.io/badge/Download-Latest%20Installer-success?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl/releases/latest)

**请始终使用最新版本。** 旧版本可能缺少硬件能力判断修复、驱动兼容更新与安全修复，且不再提供支持。COC 默认会
自动检查 GitHub Releases（每 24 小时一次），可在“设置 → 更新”中修改间隔或立即手动检查；关于页面也提供手动检查与
打开发布页的入口。

从 GitHub Releases 下载最新安装包。请先卸载原版 Control Center 与 Fn hotkeys and OSD，再运行安装包。安装包内置
.NET 11 自包含运行时，会在安装驱动前检查 Clevo Insyde ACPI 桥硬件，随后调用安装助手完成组件检查与驱动修复。
正式安装的版本将设置、趋势历史与日志保存在
`%LOCALAPPDATA%\ClevoOpenControl`，本地编译运行则保存在可执行文件旁；覆盖安装会保留正式安装的数据并移除旧版遗留的程序文件，卸载时会移除已安装文件、安装标记以及 LocalAppData 中的数据。

## 编译

编译工具以便携方式放在工作目录的 `.tools\` 中，不向系统安装编译环境。驱动载荷已包含在 `drivers\` 目录中。

```text
ClevoOpenControl.slnx         解决方案
ClevoOpenControl.Core\        模型、硬件协议、遥测与系统服务
ClevoOpenControl.UI\          共享样式、控件、OSD、托盘与合成服务
ClevoOpenControl.Views\       功能页面与对话框
ClevoOpenControl\             主程序入口与主窗口
ClevoOpenControl.SetupHelper\ 本地化安装助手
ClevoOpenControl.Probe\       只读能力与遥测探测工具（需要管理员权限）
ClevoOpenControl.Tests\       离线回归测试程序（不随应用安装）
native\                       Rust 工作区（可移植逻辑与 Win32 系统辅助，生成 coc_native.dll）
drivers\                      PawnIO、AcpiBridge 驱动包与 DCHU 组件
installer\                    FluentSetup 工程
scripts\                      环境与构建脚本
```

在仓库根目录执行：

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

脚本会将便携版 .NET 11 SDK、Rust 工具链、GNU binutils 和 FluentSetup CLI 下载到 `.tools\`，将锁定版本的 Rust
依赖拉取到便携 cargo 缓存，编译原生内核、主程序并生成安装包。已有工具链时，只需重建安装包：

```powershell
.\scripts\build.ps1 -Installer
```

运行离线回归测试，无需启动主程序：

```powershell
.\.tools\dotnet\dotnet.exe build ClevoOpenControl.slnx -c Release
.\.tools\dotnet\dotnet.exe .\ClevoOpenControl.Tests\bin\Release\net11.0-windows\ClevoOpenControl.Tests.dll
```

本地预览使用 `scripts\build.ps1` 生成的 `publish\app` 目录；仅编译解决方案不会生成该发布目录：

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

安全模式使用模拟设备和内存中的临时配置，不加载常规配置，也不加载 DCHU。以上命令的预览日志位于
`publish\app\data\preview\logs`；安装版的预览日志位于 `%LOCALAPPDATA%\ClevoOpenControl\preview\logs`。
安全模式仍需管理员权限。使用 Windows 10 1809+（LTSC/Enterprise）或 Windows 11 23H2+ x64，以及 Windows PowerShell 5.1 或 PowerShell 7。

## 翻译

界面与安装助手共用 `ClevoOpenControl/Assets/Lang/` 下的语言资源，语言列表由 `languages.json` 声明。资源格式、
本地化接口与新增语言的步骤见 [docs/TRANSLATION.md](docs/TRANSLATION.md)。README 翻译：
[English](README.md) · [简体中文](README.zh-Hans.md) · [繁體中文](README.zh-Hant.md)。

## 致谢

- **[Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** — 界面结构、卡片布局、
  导航与状态圆点样式参考。
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** — 单键 120-LED 矩阵布局与协议参考。
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** — 旧款 DCHU 命令 103 键盘协议与
  键盘类型识别参考。
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** — DCHU 15 色键盘灯效、风扇转速补偿与
  涡轮标志参考。
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** — PK04(1)/0xC1 占空比协议与风扇控制
  安全性研究参考。
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** — Clevo ACPI 与 WMI 接口参考。
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** — GPU 的 D3 无唤醒检测、采样间隔与
  EcoQoS 思路参考。
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** — 处理器核心不休眠、HAGS 开关与蓝光滤镜重新应用思路参考。
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — CPU、GPU、内存、主板与硬盘的后备传感器。
- **[Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)** — 统一 `VectorIcon` 渲染器（侧栏、托盘、标题栏、卡片、OSD 与安装助手）使用的官方单色 Regular 轮廓与填充；彩色 SVG 资源通过微软 `SvgImageSource` 原样显示。
- **[思源黑体 Source Han Sans](https://github.com/adobe-fonts/source-han-sans)** — 应用界面可变字体（2.005R 中国与台湾子集），依据 SIL Open Font License 1.1 原样捆绑（© 2014–2025 Adobe）。
- **[THRM](https://github.com/TIANLI0/THRM)** — 趋势图交互与历史记录持久化策略参考。

完整的上游参考清单、归属时间线、Control Center 3.0 参考与 Rust 迁移规划见 [docs/UPSTREAMS.md](docs/UPSTREAMS.md)、[docs/CC_REFERENCE.md](docs/CC_REFERENCE.md) 与 [docs/RUST_PLAN.md](docs/RUST_PLAN.md)。

## 第三方组件与二进制声明

完整许可文本见 [NOTICE.md](NOTICE.md)。

| 组件 | 版本 | 许可证 | 用途 |
|---|---|---|---|
| [.NET SDK / .NET 11 Runtime](https://dotnet.microsoft.com/) | 11.0.101 / 11.0.x | MIT | 运行时与编译工具链 |
| [Rust](https://www.rust-lang.org/) | 1.100.1 | MIT / Apache-2.0 | 原生内核编译工具链 |
| [GNU binutils](https://www.gnu.org/software/binutils/) | 2.47 | GPL-3.0-or-later | Rust GNU 目标的便携汇编器与 dlltool |
| [windows-rs（windows-sys）](https://github.com/microsoft/windows-rs) | 0.101.0 | MIT / Apache-2.0 | 原生内核中的 Win32 进程与系统绑定 |
| [Windows App SDK (WinUI)](https://learn.microsoft.com/windows/apps/windows-app-sdk/) | 2.7.2 | MIT | WinUI 3 控件、窗口与主题 |
| [NAudio.Wasapi](https://github.com/naudio/NAudio) | 3.4.0 | MIT | 音量与静音控制 |
| [TaskScheduler](https://github.com/dahall/TaskScheduler) | 2.12.2 | MIT | 自启动任务 |
| [System.Management](https://learn.microsoft.com/dotnet/api/system.management) | 11.0.1 | MIT | WMI 查询与回退 |
| [FluentSetup](https://github.com/TIANLI0/FluentSetup) | 1.6.1 | MIT | 安装包构建 |
| [PawnIO](https://github.com/namazso/PawnIO) | 2.2.0 | LGPL-2.1-or-later | Intel MSR/PCH/SMBus 与只读 AMD 17h–1Ah 遥测 |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | CPU/GPU/内存/主板/硬盘后备传感器 |
| [Lucide](https://github.com/lucide-icons/lucide) | 1.94.0 | ISC / MIT | 保留的线条图标（GPU、风扇、风） |
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) | — | MIT | 统一 `VectorIcon` 路径表中的单色图标轮廓与填充 |
| [思源黑体 Source Han Sans](https://github.com/adobe-fonts/source-han-sans) | 2.005R | SIL OFL 1.1 | 应用界面可变字体（中国与台湾子集，原样捆绑） |
| AcpiBridge、AcpiBridge1 与 DCHU 驱动包 | 1.0.0.9 / 7.0.67.0 | OEM | ACPI 桥与 DCHU 组件 |

`drivers\AcpiBridge*`、`drivers\DCHU\InsydeDCHU.dll` 与 `drivers\PawnIO_setup.exe` 是原样分发的厂商或上游
二进制文件，版权归各自所有者所有，不属于本项目的 GPL 许可范围。本项目不主张对任何厂商二进制、驱动、固件或商标的
所有权。LibreHardwareMonitor 会加载已安装显卡驱动提供的厂商库（`nvapi64.dll`/`nvml.dll`、`atiadlxx.dll`、
`ControlLib.dll`），不随软件分发这些库。详见 [docs/PLATFORM.md](docs/PLATFORM.md)。

## 日志与清理

正式安装的版本将设置、趋势历史与日志存放在 `%LOCALAPPDATA%\ClevoOpenControl`，包括 `settings.json`、
`trend-history.bin` 与 `logs\` 下的 `app.log`、`setup-helper.log`。本地源码或编译输出目录运行的程序不属于安装副本，
其 `data\` 与 `logs\` 保存在可执行文件旁，测试日志不会与正式安装的日志混在一起。日志会记录启动时的环境信息，以及失败或
未完整执行的操作；正常完成的常规操作不写入日志。相同消息在 5 分钟内只记录一次；超过大小上限后自动轮转并保留
一个备份，过期日志按设置中的保留时间清理，默认保留 3 天。设置页的“打开日志目录”可直接打开当前日志文件夹。

**设置 → 导出诊断包**会将 `report.txt`、`capabilities.json`、`telemetry.json`、`settings.json` 和可用日志保存为本地 ZIP。
分享前请检查序列号、路径等信息。安全模式只导出前三个文件，使用模拟硬件与遥测数据，不附带配置文件和日志。

**Control Center 屏蔽**会核对可执行文件路径与已注册的安装目录或 Windows 应用包，不只看进程名或任务名。COC 会停止已确认的
进程并暂时禁用其启动项。关闭屏蔽只恢复 COC 已备份且仍可核实的启动项，不覆盖替换项，也不重启已停止的进程。
屏蔽关闭时，COC 会在正常启动时重试未完成的恢复；卸载 COC 前也会尝试恢复。

**导入 CC 配置**仅在确认后将支持的设置导入 COC，不卸载程序。**清理 CC**不要求先导入，也不依赖旧配置是否存在。
如需保留旧配置，请先导入。确认清理后，COC 可为所有用户卸载已核实的 Control Center 和 Fn 热键组件，并永久移除相关数据。
没有安装登记时，只清理能够核实目标软件包已不存在的失效 CC 快捷方式，保留启动项备份、配置和归属存疑的项目。
不会清理 `CCDCHUService` 或驱动存储。重启 Windows 需另行确认。

## 注意事项

- EC 与 ACPI 固件写入、显卡控制和驱动变更可能导致笔记本不稳定。请仅在自己拥有的硬件上使用应用提供的功能；
  风扇曲线、风扇偏移、功耗限制、显卡功耗上限、显卡切换、充电阈值与驱动更新风险自负。
- 请先卸载原版 Control Center 与 Fn hotkeys and OSD 再安装 COC，不要同时运行。
- 卸载原版 Control Center 可能移除 AcpiBridge 或 DCHU 驱动组件，安装助手会在首次安装、每次更新和手动运行时检查自带的 DCHU 文件并修复驱动。
- 显卡切换、驱动安装与清理可能需要重启，重启前都会先确认。
- 显卡管理中的关闭应用和短暂重启独显会导致占用对应显卡的应用关闭，请先保存工作。仅在没有显示器连接到独显的
  混合或动态模式下才允许重启独显。

## 赞赏

如果 Clevo Open Control 对你有帮助，欢迎扫描下方二维码支持作者：

![赞赏二维码](ClevoOpenControl.Views/Assets/Donate/donate_qr.png)

问题反馈与硬件能力信息可通过 GitHub Issues 提交。

## 许可证

本项目采用 GNU General Public License v3.0 或更高版本授权，详见 [LICENSE](LICENSE) 与 [NOTICE.md](NOTICE.md)。
随附的第三方二进制文件仍适用其各自许可证。
