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
使用的 EC、ACPI 与 DCHU 接口控制硬件；根据当前机型的检测结果，不可用的项目会隐藏、禁用或仅供查看。

## 截图

以下预览使用模拟设备和读数，实际可用的控件取决于机型。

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
| <img src="docs/screenshots/theme.png" width="100%" alt="浅色主题" /> | <img src="docs/screenshots/tray-zh-CN.png" width="48%" alt="托盘菜单" /> <img src="docs/screenshots/osd-zh-CN.png" width="48%" alt="OSD" /> |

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
   安装程序检查 `ACPI\CLV0001` 和 `ACPI\CLV0002`。检测到任一设备即可继续；两者都没有或查询失败时，取消安装并回滚已复制的文件。
   缺少 .NET 11 Desktop Runtime 时，安装包会从微软官方
   下载并安装；失败时会给出官方下载链接，手动安装后可重新运行安装包。
3. 安装助手只处理检测到的 ACPI 桥。缺少驱动时安装，旧版更新，已正常绑定同版或更高版本时跳过。
   只有 `ACPI\CLV0002` 需要 `CCDCHUService`。
   `CCDCHUService` 缺失时可能需要修复 AcpiBridge1。服务使用原厂驱动包，COC 和 Probe 使用私有的 `DCHU\InsydeDCHU.dll`（支持 `SetDCHU_DataEx`）。
   Intel 和 AMD 17h–1Ah 系列处理器使用系统共享的 PawnIO 驱动。仅在确认缺失或版本较旧时，安装助手才运行完整的 `PawnIO_setup.exe`。
   设备可用但版本记录不可靠时复用现有驱动。COC 从自己的 `PawnIO\` 目录加载签名模块，其他处理器使用 ACPI、EC 或 Windows 回退。
   如提示需要重启，请重启 Windows 后再次检查驱动状态。
4. 首次启动会显示使用须知，说明直接读写 ACPI、EC 与硬件设置的风险。若无法保存确认结果，COC 会提示错误并在初始化硬件前退出。
   启动时会复核 ACPI 桥设备与机型信息，检测到硬件变化或设备缺失时给出提示。若组件仍有缺失，概览页会显示警告，可在“设置 → 驱动与依赖”
   中运行安装助手修复。

## 功能

- **概览** — 显示 CPU、GPU、主板与电池、内存与硬盘遥测，以及性能模式、默认风扇规则、Windows 电源模式、显卡切换、
  内屏型号与显示模式、Fn 与 Win 锁、Caps/Num/Scroll 状态和显示与音频控制。不支持的项目自动隐藏，托盘菜单与界面共用
  检测到的性能模式列表。显存频率可切换显示芯片频率或等效频率。Control Center 进程仍在运行或未能完成核实时会显示警告。
- **自适应布局** — 各页面使用统一的响应式卡片布局，卡片保持自然高度，窗口变宽或最大化时自动增加列数并利用横向
  空间，不会把单张卡片拉成长条。概览页在默认宽度下保持原布局，最大化后显卡切换并入上方一行。
- **温度** — 显示处理器封装温度，Intel CPU 还提供各核心温度与 PCH 温度；此外显示显卡核心与显存温度、Intel SMBus
  平台的内存模块温度和硬盘温度。不支持的卡片和传感器会自动隐藏，无法读取的传感器显示 N/A。核心随卡片宽度自动
  分栏，封装温度与数值列对齐。主板卡片在 PCH 温度上方显示固件报告的主板产品名，包括非空的 OEM 占位文本。
  底部趋势图可切换最近 15 分钟、1 小时或 3 小时。
- **显卡活动** — 各显卡模式下显卡切换卡片都会显示 GPU 活动并提供显卡管理入口。窗口可按核显或独显分别查看正在
  使用对应显卡的应用（列表来自 Windows GPU Engine 计数器，有 NVIDIA 驱动时还会合并其进程列表）并关闭应用；
  在混合或动态模式下还可短暂重启独显，让 Windows 将应用迁移到核显、使独显进入低功耗状态。系统外壳进程
  不会被关闭，设备也不会被永久停用。电源状态检测与管理支持 NVIDIA、AMD 与 Intel 显卡；重启需要 Windows 10
  2004 或更高版本、管理员权限、混合或动态模式，且没有显示器连接在独显上。应用列表可按需刷新，也可开启每
  8 秒自动刷新（默认关闭）。
- **散热控制** — 切换到“自定义”后，选择已探测的风扇编辑曲线，也可导入或导出 JSON。十点曲线按性能模式和风扇保存。
  经典四点表为全局设置，只能编辑中间两点，首尾由固件决定。中间点占空比允许 0–100%，主动控制输出最低 20%。
  支持手动控制但没有可写固件表时，软件曲线仅在自定义模式开启主动控制后运行。若风扇表读取不完整，COC 会保留原曲线，
  在读全之前不能编辑或开启主动控制。转速补偿、涡轮和寂静模式取决于固件支持。无法确认最大或 MAX-Q 模式时，可通过
  `0xC1` 请求满速，命令成功不代表实测转速已达最大值。若提示无法交还固件控制，请检查风扇并在散热页重试自动模式。
  选择风扇模式即发送请求。若只显示保存值，可以在下拉列表中直接重选同一项。
  开启主动风扇控制或转速补偿会自动切换到“自定义”。主动控制开关反映当前是否正在运行。
  若固件持续返回零模式位，主动控制会尝试运行软件曲线，不写固件表。
  只有各路占空比回读都匹配时才显示“软件曲线运行中”。散热页依次显示曲线、最多四路风扇的转速和占空比、功能选项。
  本地曲线缺失或无效时，在散热页选择“从固件读取曲线”；仅支持软件曲线时选择“使用内置曲线”。确认后只修复列出的本地通道，
  不写入风扇表，不启动主动控制。请检查曲线后再应用。
- **性能** — 实时功耗下方的“当前功耗限制”并列显示三种来源：DCHU AppSettings 第 6 页缓存的 PL1、PL2 和 PL1 时间，18 号缓冲区报告的平台值，
  以及受支持的 Intel 处理器上 MSR `0x610` 和 `0x601` 的寄存器读数。报告值不是 BIOS 默认值，核验保存值也不能确认寄存器变化或实际功耗。
  软件允许 1–330 W，PL1 不得高于 PL2。PL1 时间直接输入支持的秒数（如 `96`），留空沿用原值。悬停可查看可用值，灰字不会写入。
  PL2 时间和 PL4 峰值功耗（W）只读。NVIDIA 仅在驱动提供时显示请求上限，它可能与驱动执行上限不同。另提供功耗趋势图和受支持的 Windows 处理器策略、HAGS 设置。
- **遥测来源** — CPU 频率由 Windows PDH 计数器估算，未取得的样本不当作零值。Intel CPU 的温度、封装功耗、电压与实时限制
  通过签名的 PawnIO `IntelMSR` 读取；PCH 温度
  使用 `IntelPCHThermal`，以 `IntelOOBMSM` PMT 作为回退；DDR5 内存温度通过 PawnIO `SmbusI801` 读取 SPD5118。
  在 AMD 17h–1Ah 系列 CPU 上，通过签名的 PawnIO `AMDFamily17` 模块以只读方式读取 Tctl/Tdie 温度、封装功耗与
  SVI2 电压，不执行 SMU/PM 表写入；其他 CPU 及不可用的 AMD 传感器回退到 ACPI 热区或 EC 遥测包，无法读取的项目
  保持隐藏。硬盘温度优先读取原生 NVMe SMART。GPU 遥测优先直接读取 NVIDIA 驱动的 `nvml.dll`，不可用时回退到 `nvidia-smi` 并兼容旧驱动
  字段，所有显卡都会回退到按适配器 LUID 过滤的 Windows GPU 计数器。设置中开启后，LibreHardwareMonitor 仅作为
  后备补充这些接口未提供的 GPU 字段（如显存温度）。NPU 使用率通过 Windows 的神经网络
  GPU Engine 计数器读取，支持 Intel AI Boost 与 AMD NPU；驱动未提供计数器时隐藏该行。混合显卡处于 D3 休眠或
  停用时不唤醒显卡，暂停相关轮询并在启动探测时跳过 NVIDIA 查询，在概览页标注状态；显卡名称从 PnP 保留，唤醒后补全延迟的
  NVIDIA 能力。NVIDIA 显存频率会结合最大显存频率与位宽，从驱动提供的半数据速率换算为与 HWiNFO 一致的芯片频率
  和等效频率。采样间隔可选 1、2、3、5 秒，默认 2 秒。
- **灯光** — 白背光仅调节亮度（0–2 或 0–5 档）。旧式单区、三区 RGB 使用 DCHU 命令 103，必要时回退到 `CLEVO_GET` WMI。
  现代 4–6 区键盘使用 44 号包。单键 RGB 和灯条分别检测 HID，独立重置。RGB 键盘仅在缓存的开关和时长均有效时显示熄灯计时器；
  这些缓存只作为兼容性依据，不是计时器实时读数。支持单键闪烁、按键波纹和淡入淡出。预览遵循 Windows
  显示动画设置。内嵌取色器包含色域、色相条、16 色预设与 R/G/B/HEX 输入，灯效不支持调色时，色板仍显示但不可操作。切回自定义时保留原配色。支持逐键
  行填充/清除、全分区套色、灯条预设、颜色记忆与立即熄灭/恢复。预览下方显示当前配置摘要。
  光条色板始终显示，仅在静态模式下可选色。呼吸预览会在每次变暗时切换到下一种颜色，循环显示七种颜色。
- **其他** — “其他”页集中放置设备的次要信息，并取代原版 Fn hotkeys and OSD 的功能，支持 Fn 锁、Win 锁、
  Fn 与 Win 交换以及 Caps、Num、Scroll 状态。页面将固件读取结果（EC 版本与 Fn 锁状态）和当前设备的固件 Fn
  快捷键定义合并到同一面板；Fn 键无法重映射。性能模式、触摸板、Fn 锁与键盘背光使用应用 OSD，亮度、音量、
  静音与飞行模式使用 Windows 原生 OSD。
- **显示与音频** — 蓝光滤镜默认关闭，提供亮度、音量与静音控制。OSD 透明度可选 0–100%，默认 50%；显示时长可选
  1–5 秒，默认 2 秒；OSD 定位到当前显示器工作区，并在分辨率或 DPI 变化后重新定位；所有提示都带有居中图标徽章。
- **电池** — 显示电池图标、容量详情、最高显示 100% 的健康度、按 Control Center BatteryUtility 阈值判定的状态
  （健康、衰退、需更换）、损耗、循环次数，以及电池固件提供的生产日期、制造商、设备名称、序列号、唯一 ID 与化学类型，
  另显示充放电功率、电压和趋势图。充电保护使用 FlexiCharger 30/31 或已确认的旧式 119/118 通道。
  仅从 17 号缓冲区读到的阈值只供查看。更改和恢复均在原通道核验。若提示仅确认 FlexiCharger 已恢复关闭状态，
  不代表原阈值也已恢复，请刷新后检查。
- **内存与 NPU** — 显示插槽占用、内存类型与频率，以及检测到可用的计算加速器并能够读取时显示 NPU 使用率。
- **系统信息** — 点击标题栏型号徽标查看 BIOS、EC、序列号、UUID、主板与 ACPI 桥信息；Windows 版本名称按当前
  界面语言显示。
- **设置** — 采用紧凑的自适应卡片网格，界面支持简体中文、繁体中文与英文，提供主题切换、采样间隔、显存芯片频率/等效频率切换、独立的屏幕显示
  （OSD）卡片、启动行为、关闭时最小化到托盘、托盘悬停状态提示、自启动任务、Control Center 屏蔽、独立的配置导入和 CC 清理、统一的驱动与依赖
  状态列表、自动检查更新（默认开启，每 24 小时检查一次，可调整间隔；发现新版本时显示非模态更新横幅与托盘提示，
  关闭自动检查后仍可手动检查并打开发布页）、日志保留时间，以及驱动目录和日志目录入口。
  “打开驱动目录”直达 COC 随附的 `drivers` 子目录，不是 Windows 驱动存储。
- **关于** — 显示应用信息、版本、开源仓库、常见问题及 Issues、赞助与更新日志入口，开发者卡片带 GitHub 头像并每日
  刷新资料，附开源声明；赞助按钮打开可扫描的二维码对话框。
- **安装助手** — 提供本地化界面，负责组件检查、驱动安装更新与修复。
- **托盘菜单** — 右键单击托盘图标可切换性能模式、显示窗口或退出。用 ↑/↓ 或 Home/End 移动，按 Enter 或空格执行，
  按 Esc 关闭。读取不到当前模式时不显示勾选标记。
- **后台运行** — 窗口隐藏时暂停完整遥测，托盘提示只读取少量传感器。主动温控或等待交还风扇控制时，COC 不降低进程优先级，
  也不启用 EcoQoS。遥测不上传，更新检查和关于页只读取 GitHub 公开信息。

## 使用说明

- **开机自启动** — 每次安装或升级只应用一次最终的勾选结果，之后可在设置页更改。COC 会核对高权限登录任务的归属，操作失败时提示。
- **保存设置** — 保存失败时保留原配置，请检查磁盘空间和写入权限。如果提示更改已生效但偏好未保存，请先核对设备当前设置再重试。
- **主动温控** — 每个受控槽位都需要独立曲线。若经典表不包含已探测到的 SYS 风扇，仍可编辑表内曲线，但不能开启主动控制。
  独显全部休眠或停用时，GPU 风扇改用 CPU 温度。若有独显休眠或停用，其他独显仍活动或状态未知，
  或者温度数据过期，COC 会停止主动控制并尝试将控制权交还固件。
- **更新与唤醒** — 更新时仅在核验恢复任务后保留风扇手动控制。若新实例未能接管，恢复任务会尝试交还固件；
  在此之前手动接管成功也会取消本次恢复。唤醒时会检查实时风扇模式，不会单凭缓存的性能配置切换性能模式。
  只有首次安装且没有已有风扇选择时才初始化为“自动”。更新和覆盖安装保留风扇模式和曲线；若有待交接的主动控制，
  COC 会重新核对设备、模式和转速反馈，再恢复软件曲线。
  “已退出手动控制，已请求自动模式”表示 COC 不再手动控制风扇，不代表已读到固件的实时模式。
- **概览与遥测** — 仅显示当前机型支持且可读取的指标，隐藏项不占空间。混合显卡处于 D3 休眠时不会为了读取传感器
  而唤醒显卡，显卡卡片显示“D3 休眠”，系统或应用正常唤醒后恢复。显卡切换需要重启，操作前会先确认。内屏显示卡片显示
  可核实的内屏型号、分辨率与刷新率。内屏无法调整时只读显示；若仅有首选模式，将明确标注，不当作实时值。
  关闭窗口默认最小化到托盘，可在设置中改为直接退出；从托盘恢复时保留之前的普通或最大化状态。
- **处理器策略** — 按核心类型和供电方式调整当前 Windows 电源计划的 EPP 和最高频率，不写 MSR。未检测到电池时，隐藏并保留电池值。
  物理核心数来自 Windows。只有一类核心时显示为“处理器”，不分大小核。最高频率是检测到的睿频上限，不是实时频率。
  读不到某类核心的上限时，隐藏该类的频率设置，仍可使用受支持的 EPP 设置。
  EPP 越低越偏向性能。频率选 0 表示不限频（若支持）。自动列出可用的核心类型；点击“应用”只保存该项中修改过的值，
  各类核心的范围和步长分别校验，不会将大核的设置复制给小核。
  动态处理器状态或核心解除停泊的交流电和电池设置不一致时，会显示“混合”和两组值。
  开关中间的短横表示混合或自定义状态，首次点击切换为开启。动态处理器状态将当前计划的两种供电设置改为 5–100% 或 100–100%。
  核心解除停泊按所选核心类别修改所有计划的两种供电设置。开启时，保持 100% 的逻辑处理器不进入停泊；关闭时下限为 0%，
  由 Windows 按需停泊。支持区分类别的混合架构处理器会显示独立开关。原有中间值在操作前保持不变。
  COC 只记住已写入并核验成功的开关选择。更新或覆盖安装后，在同一设备和核心布局下，仅恢复这些类别中发生变化的值。
  普通启动和刷新页面不会强制覆盖 Windows 设置。
- **灯光与电池** — 取色器与配置摘要即时更新；立即熄灭会记住熄灭前的状态，供恢复上次灯光使用。
  键盘和灯条分别判断亮度，亮度为零时对应的“立即熄灭”按钮置灰。灯光编辑失败时，COC 会尝试恢复
  受影响的缓存字段并重发原命令。缓存核验通过不代表实际灯效已恢复，请查看设备。蓝光滤镜通过显示 Gamma
  校准实现，在显示设置变化或系统唤醒后重新应用。缺失的电量和电压不显示为零，满充容量不替代设计容量。
  即使无法计算健康百分比，也可按循环次数或使用年限提示更换。
- **趋势图** — 悬停图表时显示时间、曲线名称与数值。在图表上拖拽可框选时间范围放大，点击“重置缩放”按钮或双击图表
  恢复完整范围。历史数据按所选范围保存在本地，过期样本自动清理，卸载时随用户数据删除，不会上传。应用重启、
  最小化或睡眠恢复后若采样中断，只保留最新连续曲线。
- **硬件迁移** — COC 只按已确认的能力调整配置。切换到经典四点表时，会保留各性能模式编辑过的十点曲线；
  切回十点表时恢复原曲线。若修改了转换后的四点曲线，修改只带回原先选用的模式。暂时读不到表或阈值时保留原配置。
  新配置和硬件标识一起保存。
- **驱动与卸载** — 概览页和设置页会提示当前硬件缺少的组件。如需重启，请重启后再次运行安装助手。
  安装助手保留已验证的当前驱动，仅请求 Windows 移除同源、版本更旧且未被使用的驱动包。这不能阻止 Windows Update 以后重新下发驱动。
  不要与原版 Control Center 或 Fn hotkeys and OSD 同时运行。

## 兼容性

Clevo Open Control 需要管理员权限：主程序、安装助手与探测工具均使用 `requireAdministrator` 清单，并拒绝在
非提升令牌下运行。安装需要检测到 `ACPI\CLV0001` 或 `ACPI\CLV0002` 中的至少一个。仅凭设备 ID 不能保证所有功能可用。
软件面向 Clevo Insyde 机型及其 OEM 机型，涵盖 Intel 与 AMD 平台。所有功能都会根据 CPU 厂商、
显卡厂商、固件标志和系统策略进行能力判断，Intel 专用传感器、NVIDIA 专用功耗控制以及系统不提供的处理器设置会隐藏
而非报错。Flexikey 宏与超频功能不实现。

部分功能依赖本机已安装的驱动与 Windows 版本：Intel 遥测与 AMD 17h–1Ah CPU 遥测需要随安装包提供的 PawnIO 驱动；
NVIDIA 遥测使用驱动中的 `nvml.dll`（回退 `nvidia-smi`），功耗上限使用 `nvidia-smi`；AMD GPU 传感器依赖 AMD 显示驱动；NPU 使用率需要
Windows 11 及暴露 ComputeAccelerator 计数器的 NPU 驱动；HAGS 与独显重启需要 Windows 10 2004 或更高版本。
蓝光滤镜使用标准 Windows GDI Gamma 校准，对 Intel、AMD 与 NVIDIA 显卡通用。内置载荷的许可、驱动回退与各厂商差异
见 [docs/PLATFORM.md](docs/PLATFORM.md)。

## 下载

[![下载](https://img.shields.io/badge/Download-Latest%20Installer-success?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl/releases/latest)

**建议始终使用最新版本。** 旧版本可能缺少硬件能力判断修复、驱动兼容更新与安全修复，且不再提供支持。COC 默认会
自动检查 GitHub Releases（每 24 小时一次），可在“设置 → 更新”中修改间隔或立即手动检查；关于页面也提供手动检查与
打开发布页的入口。

从 GitHub Releases 下载最新安装包。请先卸载原版 Control Center 与 Fn hotkeys and OSD，再运行安装包。安装程序会在
安装驱动前检查 Clevo Insyde ACPI 桥硬件。缺少 .NET 11 Desktop Runtime 时，安装包会从微软官方下载并安装，失败时
给出官方下载链接；随后调用安装助手完成组件检查与驱动修复。正式安装的版本将设置、趋势历史与日志保存在
`%LOCALAPPDATA%\ClevoOpenControl`，本地编译运行则保存在可执行文件旁；覆盖安装会保留正式安装的数据，卸载时一并移除。

## 编译

编译工具以便携方式放在工作目录的 `.tools\` 中，不向系统安装编译环境。驱动载荷已包含在 `drivers\` 目录中。

```text
ClevoOpenControl.slnx         解决方案
ClevoOpenControl.Core\        模型、硬件协议、遥测与系统服务
ClevoOpenControl.UI\          共享样式、控件、OSD、托盘与组合服务
ClevoOpenControl.Views\       功能页面与对话框
ClevoOpenControl\             主程序入口与主窗口
ClevoOpenControl.SetupHelper\ 本地化安装助手
ClevoOpenControl.Probe\       只读能力与遥测探测工具（需要管理员权限）
ClevoOpenControl.Tests\       离线回归测试（不随应用安装）
native\                       Rust 工作区（可移植核心逻辑，生成 coc_native.dll）
drivers\                      PawnIO、AcpiBridge 驱动包与 DCHU 组件
installer\                    FluentSetup 工程
scripts\                      环境与构建脚本
```

在仓库根目录执行：

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

脚本会将便携版 .NET 11 SDK、Rust 工具链和 FluentSetup CLI 下载到 `.tools\`，编译原生内核、主程序并生成安装包。
已有工具链时，只需重建安装包：

```powershell
.\scripts\build.ps1 -Installer
```

运行离线回归测试（含离屏 WPF 控件），无需启动主程序：

```powershell
.\.tools\dotnet\dotnet.exe build ClevoOpenControl.slnx -c Release
.\.tools\dotnet\dotnet.exe .\ClevoOpenControl.Tests\bin\Release\net11.0-windows\ClevoOpenControl.Tests.dll
```

本地预览使用 `scripts\build.ps1` 生成的 `publish\app` 目录；仅编译解决方案不会生成该发布目录：

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

安全模式使用模拟设备和内存中的临时配置，不读取日常配置，也不加载 DCHU。以上命令的预览日志位于
`publish\app\data\preview\logs`；安装版的预览日志位于 `%LOCALAPPDATA%\ClevoOpenControl\preview\logs`。
安全模式仍需管理员权限。使用 Windows 10 1809+（LTSC/Enterprise）或 Windows 11 23H2+ x64，以及 Windows PowerShell 5.1 或 PowerShell 7。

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
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — 可选的 GPU 传感器增强来源。
- **[THRM](https://github.com/TIANLI0/THRM)** — 趋势图交互与历史记录持久化策略参考。

完整的上游参考清单、归属时间线、Control Center 3.0 参考与 Rust 迁移规划见 [docs/UPSTREAMS.md](docs/UPSTREAMS.md)、[docs/CC_REFERENCE.md](docs/CC_REFERENCE.md) 与 [docs/RUST_PLAN.md](docs/RUST_PLAN.md)。

## 第三方组件与二进制声明

完整许可文本见 [NOTICE.md](NOTICE.md)。

| 组件 | 版本 | 许可证 | 用途 |
|---|---|---|---|
| [.NET SDK / .NET 11 Desktop Runtime](https://dotnet.microsoft.com/) | 11.0.101 / 11.0.x | MIT | 运行时与编译工具链 |
| [Rust](https://www.rust-lang.org/) | 1.100.1 | MIT / Apache-2.0 | 原生内核编译工具链 |
| [WPF UI](https://github.com/lepoco/wpfui) | 4.3.0 | MIT | Fluent 控件、主题与弹窗 |
| [NAudio.Wasapi](https://github.com/naudio/NAudio) | 3.4.0 | MIT | 音量与静音控制 |
| [TaskScheduler](https://github.com/dahall/TaskScheduler) | 2.12.2 | MIT | 自启动任务 |
| [System.Management](https://learn.microsoft.com/dotnet/api/system.management) | 11.0.1 | MIT | WMI 查询与回退 |
| [FluentSetup](https://github.com/TIANLI0/FluentSetup) | 1.6.1 | MIT | 安装包构建 |
| [PawnIO](https://github.com/namazso/PawnIO) | 2.2.0 | LGPL-2.1-or-later | Intel MSR/PCH/SMBus 与只读 AMD 17h–1Ah 遥测 |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | 可选 GPU 传感器增强 |
| [Fluent System Icons](https://github.com/microsoft/fluentui-system-icons) | — | MIT | WPF UI 图标字体 |
| [Lucide](https://github.com/lucide-icons/lucide) | 1.94.0 | ISC / MIT | 矢量线条图标，包含源自 Feather 的图标 |
| AcpiBridge、AcpiBridge1 与 DCHU 驱动包 | 1.0.0.9 / 7.0.67.0 | OEM | ACPI 桥与 DCHU 组件 |

`drivers\AcpiBridge*`、`drivers\DCHU\InsydeDCHU.dll` 与 `drivers\PawnIO_setup.exe` 是原样分发的厂商或上游
二进制文件，版权归各自所有者所有，不属于本项目的 GPL 许可范围。本项目不主张对任何厂商二进制、驱动、固件或商标的
所有权。LibreHardwareMonitor 会加载已安装显卡驱动提供的厂商库（`nvapi64.dll`/`nvml.dll`、`atiadlxx.dll`、
`ControlLib.dll`），不随软件分发这些库。详见 [docs/PLATFORM.md](docs/PLATFORM.md)。

## 日志与清理

正式安装的版本将设置、趋势历史与日志存放在 `%LOCALAPPDATA%\ClevoOpenControl`，包括 `settings.json`、
`trend-history.bin` 与 `logs\` 下的 `app.log`、`setup-helper.log`。本地源码或编译输出目录运行的程序不属于安装副本，
其 `data\` 与 `logs\` 保存在可执行文件旁，测试日志不会与正式安装的日志混在一起。日志只记录启动上下文以及失败或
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
