// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.SetupHelper;

/// <summary>Localized strings for the setup helper GUI (English, Simplified Chinese, Traditional Chinese).</summary>
internal static class SetupText
{
    private static readonly Dictionary<string, Dictionary<string, string>> Tables = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["AppTitle"] = "Clevo Open Control Setup Helper",
            ["Subtitle"] = "Check and install PawnIO and AcpiBridge drivers",
            ["ProgressTitle"] = "Driver status",
            ["ComponentsTitle"] = "Required components",
            ["ComponentsChecking"] = "Checking required components…",
            ["ComponentsReady"] = "All required components are ready",
            ["ComponentsMissing"] = "Missing: {0}",
            ["LogComponentsReady"] = "Required components verified (DCHU, ACPI bridge, CCDCHUService, PawnIO).",
            ["LogDchuRestored"] = "Restored private DCHU DLL: {0}",
            ["LogDchuMissing"] = "Private DCHU DLL missing: {0}",
            ["LogTitle"] = "Details",
            ["Rerun"] = "Check again",
            ["Close"] = "Close",
            ["CopyLog"] = "Copy",
            ["Copied"] = "Copied",
            ["Ready"] = "Ready",
            ["Running"] = "Checking and installing…",
            ["FinishedOk"] = "All tasks completed.",
            ["FinishedWarn"] = "Completed with warnings.",
            ["AdminOk"] = "Running with administrator privileges",
            ["AdminNeeded"] = "Administrator privileges are required to install or update drivers. Right-click the app and choose Run as administrator.",
            ["FinishedWarnMsg"] = "Some driver steps did not complete.",
            ["FinishedReboot"] = "Restart required",
            ["FinishedRebootMsg"] = "Drivers were installed or updated. Restart Windows to finish applying them.",
            ["LogRebootRequired"] = "A restart is required to complete the driver installation.",
            ["StatusWithReboot"] = "{0} (restart required)",
            ["DryRun"] = "Dry run: no drivers will be installed or changed.",
            ["AcpiGateTitle"] = "Unsupported hardware",
            ["AcpiGateMessage"] = "This PC is missing the required Clevo Insyde ACPI bridge hardware: {0}. Clevo Open Control supports Clevo Insyde models and their OEM variants; other models such as Clevo AMI models are not supported. Installation has been cancelled and temporary files will be cleaned up.",
            ["PawnIoTitle"] = "PawnIO",
            ["AcpiTitle"] = "AcpiBridge drivers",
            ["PawnChecking"] = "Checking installed PawnIO…",
            ["PawnUpToDate"] = "Already up to date ({0})",
            ["PawnInstalling"] = "Installing PawnIO {0}…",
            ["PawnUpdating"] = "Updating PawnIO {0} → {1}…",
            ["PawnInstalled"] = "PawnIO {0} installed",
            ["PawnMissing"] = "Installer not bundled; existing installation kept",
            ["PawnFailed"] = "Installation failed (exit code {0})",
            ["AcpiChecking"] = "Checking ACPI bridge devices and driver versions…",
            ["AcpiNoDevice"] = "No ACPI\\CLV0001 or ACPI\\CLV0002 device detected",
            ["AcpiNoPayload"] = "Driver package not bundled, skipped",
            ["AcpiMismatch"] = "Bundled INF does not match hardware, skipped",
            ["AcpiCurrent"] = "Already up to date ({0})",
            ["AcpiUpdating"] = "Installing driver {0} → {1}…",
            ["AcpiUpdated"] = "Updated to {0}",
            ["AcpiFailed"] = "Driver installation failed (exit code {0})",
            ["AcpiNoVersion"] = "Could not read driver version",
            ["AcpiPresent"] = "Device present, installed version {0}",
            ["DryRunSkipped"] = "Dry run: skipped actual installation",
            ["LogStarted"] = "Setup helper started (admin={0}, dryRun={1})",
            ["LogCompleted"] = "Setup helper completed (exit code {0})",
            ["LogPawnIo"] = "PawnIO: expected {0}, installed {1}",
            ["LogAcpi"] = "AcpiBridge: present devices = {0}",
            ["LogInstall"] = "Running {0} {1}",
            ["LogExit"] = "{0}: exit code {1}",
            ["Yes"] = "Yes",
            ["No"] = "No",
            ["LogVersions"] = "{0}: bundled {1}, installed {2}",
            ["LogCurrent"] = "{0}: already up to date ({1})",
            ["LogUpdating"] = "{0}: installing driver {1} → {2}",
            ["LogRemoveOld"] = "{0}: removing older driver package {1} ({2})",
            ["LogWarn"] = "{0}: {1}",
            ["LogRetry"] = "PawnIO: silent installation failed, retrying without -silent.",
        },
        ["zh-CN"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["AppTitle"] = "Clevo Open Control 安装助手",
            ["Subtitle"] = "检测并安装 PawnIO 与 AcpiBridge 驱动",
            ["ProgressTitle"] = "驱动状态",
            ["ComponentsTitle"] = "必需组件",
            ["ComponentsChecking"] = "正在检查必需组件…",
            ["ComponentsReady"] = "所有必需组件均已就绪",
            ["ComponentsMissing"] = "缺失：{0}",
            ["LogComponentsReady"] = "必需组件检查通过（DCHU、ACPI Bridge、CCDCHUService、PawnIO）。",
            ["LogDchuRestored"] = "已恢复程序自带的 DCHU DLL：{0}",
            ["LogDchuMissing"] = "程序自带的 DCHU DLL 缺失：{0}",
            ["LogTitle"] = "详细信息",
            ["Rerun"] = "重新检测",
            ["Close"] = "关闭",
            ["CopyLog"] = "复制",
            ["Copied"] = "已复制",
            ["Ready"] = "就绪",
            ["Running"] = "正在检测并安装…",
            ["FinishedOk"] = "全部任务已完成。",
            ["FinishedWarn"] = "已完成，但存在警告。",
            ["AdminOk"] = "正在以管理员身份运行",
            ["AdminNeeded"] = "安装或更新驱动需要管理员权限。请右键程序并选择“以管理员身份运行”。",
            ["FinishedWarnMsg"] = "部分驱动步骤未完成。",
            ["FinishedReboot"] = "需要重启",
            ["FinishedRebootMsg"] = "驱动已安装或更新，请重启电脑以完成安装。",
            ["LogRebootRequired"] = "需要重启电脑以完成驱动安装。",
            ["StatusWithReboot"] = "{0}（需要重启）",
            ["DryRun"] = "模拟运行：不会实际安装或修改任何驱动。",
            ["AcpiGateTitle"] = "不支持的硬件",
            ["AcpiGateMessage"] = "未检测到完整的 Clevo Insyde ACPI 桥设备：{0}。本软件仅支持 Clevo Insyde 机型及其 OEM 机型，其他机型或 Clevo AMI 机型暂不支持。安装已取消，临时文件将被清理。",
            ["PawnIoTitle"] = "PawnIO",
            ["AcpiTitle"] = "AcpiBridge 驱动",
            ["PawnChecking"] = "正在检查已安装的 PawnIO…",
            ["PawnUpToDate"] = "已是最新版本（{0}）",
            ["PawnInstalling"] = "正在安装 PawnIO {0}…",
            ["PawnUpdating"] = "正在更新 PawnIO {0} → {1}…",
            ["PawnInstalled"] = "PawnIO {0} 已安装",
            ["PawnMissing"] = "未随程序提供安装包，保留现有安装",
            ["PawnFailed"] = "安装失败（退出代码 {0}）",
            ["AcpiChecking"] = "正在检查 ACPI 桥设备与驱动版本…",
            ["AcpiNoDevice"] = "未检测到 ACPI\\CLV0001 或 ACPI\\CLV0002 设备",
            ["AcpiNoPayload"] = "未随程序提供驱动包，已跳过",
            ["AcpiMismatch"] = "内置驱动与硬件 ID 不匹配，已跳过",
            ["AcpiCurrent"] = "已是最新版本（{0}）",
            ["AcpiUpdating"] = "正在安装驱动 {0} → {1}…",
            ["AcpiUpdated"] = "已更新到 {0}",
            ["AcpiFailed"] = "驱动安装失败（退出代码 {0}）",
            ["AcpiNoVersion"] = "无法读取驱动版本",
            ["AcpiPresent"] = "已检测到设备，当前驱动版本 {0}",
            ["DryRunSkipped"] = "模拟运行：已跳过实际安装",
            ["LogStarted"] = "安装助手已启动（管理员={0}，模拟运行={1}）",
            ["LogCompleted"] = "安装助手已完成（退出代码 {0}）",
            ["LogPawnIo"] = "PawnIO：期望版本 {0}，已安装 {1}",
            ["LogAcpi"] = "AcpiBridge：检测到的设备 = {0}",
            ["LogInstall"] = "运行 {0} {1}",
            ["LogExit"] = "{0}：退出代码 {1}",
            ["Yes"] = "是",
            ["No"] = "否",
            ["LogVersions"] = "{0}：内置 {1}，已安装 {2}",
            ["LogCurrent"] = "{0}：已是最新版本（{1}）",
            ["LogUpdating"] = "{0}：正在安装驱动 {1} → {2}",
            ["LogRemoveOld"] = "{0}：正在移除旧驱动包 {1}（{2}）",
            ["LogWarn"] = "{0}：{1}",
            ["LogRetry"] = "PawnIO：静默安装失败，正在重试。",
        },
        ["zh-TW"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["AppTitle"] = "Clevo Open Control 安裝助手",
            ["Subtitle"] = "偵測並安裝 PawnIO 與 AcpiBridge 驅動程式",
            ["ProgressTitle"] = "驅動程式狀態",
            ["ComponentsTitle"] = "必要元件",
            ["ComponentsChecking"] = "正在檢查必要元件…",
            ["ComponentsReady"] = "所有必要元件皆已就緒",
            ["ComponentsMissing"] = "缺失：{0}",
            ["LogComponentsReady"] = "必要元件檢查通過（DCHU、ACPI Bridge、CCDCHUService、PawnIO）。",
            ["LogDchuRestored"] = "已恢復程式內建的 DCHU DLL：{0}",
            ["LogDchuMissing"] = "程式內建的 DCHU DLL 缺失：{0}",
            ["LogTitle"] = "詳細資訊",
            ["Rerun"] = "重新偵測",
            ["Close"] = "關閉",
            ["CopyLog"] = "複製",
            ["Copied"] = "已複製",
            ["Ready"] = "就緒",
            ["Running"] = "正在偵測並安裝…",
            ["FinishedOk"] = "所有工作已完成。",
            ["FinishedWarn"] = "已完成，但有警告。",
            ["AdminOk"] = "正在以系統管理員身分執行",
            ["AdminNeeded"] = "安裝或更新驅動程式需要系統管理員權限。請以滑鼠右鍵點擊程式並選擇「以系統管理員身分執行」。",
            ["FinishedWarnMsg"] = "部分驅動程式步驟未完成。",
            ["FinishedReboot"] = "需要重新啟動",
            ["FinishedRebootMsg"] = "驅動程式已安裝或更新，請重新啟動電腦以完成安裝。",
            ["LogRebootRequired"] = "需要重新啟動電腦以完成驅動程式安裝。",
            ["StatusWithReboot"] = "{0}（需要重新啟動）",
            ["DryRun"] = "模擬執行：不會實際安裝或修改任何驅動程式。",
            ["AcpiGateTitle"] = "不支援的硬體",
            ["AcpiGateMessage"] = "未偵測到完整的 Clevo Insyde ACPI 橋接裝置：{0}。本軟體僅支援 Clevo Insyde 機型及其 OEM 機型，其他機型或 Clevo AMI 機型暫不支援。安裝已取消，暫存檔案將被清理。",
            ["PawnIoTitle"] = "PawnIO",
            ["AcpiTitle"] = "AcpiBridge 驅動程式",
            ["PawnChecking"] = "正在檢查已安裝的 PawnIO…",
            ["PawnUpToDate"] = "已是最新版本（{0}）",
            ["PawnInstalling"] = "正在安裝 PawnIO {0}…",
            ["PawnUpdating"] = "正在更新 PawnIO {0} → {1}…",
            ["PawnInstalled"] = "PawnIO {0} 已安裝",
            ["PawnMissing"] = "未隨程式提供安裝包，保留現有安裝",
            ["PawnFailed"] = "安裝失敗（結束代碼 {0}）",
            ["AcpiChecking"] = "正在檢查 ACPI 橋接裝置與驅動程式版本…",
            ["AcpiNoDevice"] = "未偵測到 ACPI\\CLV0001 或 ACPI\\CLV0002 裝置",
            ["AcpiNoPayload"] = "未隨程式提供驅動程式包，已略過",
            ["AcpiMismatch"] = "內建驅動程式與硬體 ID 不符，已略過",
            ["AcpiCurrent"] = "已是最新版本（{0}）",
            ["AcpiUpdating"] = "正在安裝驅動程式 {0} → {1}…",
            ["AcpiUpdated"] = "已更新到 {0}",
            ["AcpiFailed"] = "驅動程式安裝失敗（結束代碼 {0}）",
            ["AcpiNoVersion"] = "無法讀取驅動程式版本",
            ["AcpiPresent"] = "已偵測到裝置，目前驅動版本 {0}",
            ["DryRunSkipped"] = "模擬執行：已略過實際安裝",
            ["LogStarted"] = "安裝助手已啟動（系統管理員={0}，模擬執行={1}）",
            ["LogCompleted"] = "安裝助手已完成（結束代碼 {0}）",
            ["LogPawnIo"] = "PawnIO：預期版本 {0}，已安裝 {1}",
            ["LogAcpi"] = "AcpiBridge：偵測到的裝置 = {0}",
            ["LogInstall"] = "執行 {0} {1}",
            ["LogExit"] = "{0}：結束代碼 {1}",
            ["Yes"] = "是",
            ["No"] = "否",
            ["LogVersions"] = "{0}：內建 {1}，已安裝 {2}",
            ["LogCurrent"] = "{0}：已是最新版本（{1}）",
            ["LogUpdating"] = "{0}：正在安裝驅動程式 {1} → {2}",
            ["LogRemoveOld"] = "{0}：正在移除舊驅動程式包 {1}（{2}）",
            ["LogWarn"] = "{0}：{1}",
            ["LogRetry"] = "PawnIO：靜默安裝失敗，正在重試。",
        },
    };

    public static string Language { get; set; } = "en";

    public static string ResolveLanguage(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            string code = requested.Trim();
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return code.Contains("TW", StringComparison.OrdinalIgnoreCase) || code.Contains("HK", StringComparison.OrdinalIgnoreCase) ? "zh-TW" : "zh-CN";
            if (code.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return "en";
        }
        try
        {
            ushort langId = GetUserDefaultUILanguage();
            if ((langId & 0x3FF) == 0x04)
                return langId is 0x0404 or 0x0C04 or 0x1404 ? "zh-TW" : "zh-CN";
        }
        catch { }
        return "en";
    }

    public static string T(string key, params object[] args)
    {
        if (!Tables.TryGetValue(Language, out var table)) table = Tables["en"];
        if (!table.TryGetValue(key, out var value) && !Tables["en"].TryGetValue(key, out value)) return key;
        try { return args.Length == 0 ? value : string.Format(value, args); }
        catch { return value; }
    }

    [DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();
}
