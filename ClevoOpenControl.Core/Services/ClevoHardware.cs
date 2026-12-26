// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>Identifies the two Clevo Insyde AcpiBridge devices declared by the bundled driver INF files.</summary>
public static class ClevoHardware
{
    public const string AcpiBridgeId = @"ACPI\CLV0001";
    public const string AcpiBridge1Id = @"ACPI\CLV0002";
    public const string PawnIoDevicePath = @"\\.\PawnIO";
    public const string PawnIoGlobalPath = @"\\?\GLOBALROOT\Device\PawnIO";

    public static IReadOnlyList<string> PawnIoDevicePaths { get; } = [PawnIoDevicePath, PawnIoGlobalPath];

    public static IReadOnlyList<string> CoreAcpiIds { get; } = [AcpiBridgeId, AcpiBridge1Id];

    public static bool DeviceExists(string deviceId) =>
        !string.IsNullOrWhiteSpace(deviceId) && BridgeInventory.Detect()?.Instances(deviceId).Count > 0;

    public static IReadOnlyList<string> PresentCoreAcpiIds(HardwareCapabilities caps)
    {
        // Preserve the first observed device-ID casing while using the Rust core for matching.
        string? first = null, second = null;
        foreach (var device in caps.AcpiDevices)
        {
            int index = HardwareRulesNative.CoreIdIndex(device.DeviceId);
            if (index == 0 && first is null) first = device.DeviceId;
            else if (index == 1 && second is null) second = device.DeviceId;
        }
        var result = new List<string>(2);
        if (first is not null) result.Add(first);
        if (second is not null) result.Add(second);
        return result;
    }

    internal static int CoreMaskFromIds(IEnumerable<string> ids)
    {
        int mask = 0;
        foreach (string id in ids)
        {
            int index = HardwareRulesNative.CoreIdIndex(id);
            if (index >= 0) mask |= 1 << index;
        }
        return mask;
    }

    internal static IReadOnlyList<string> CoreIdsFromMask(int mask)
    {
        var result = new List<string>(2);
        if ((mask & 0x01) != 0) result.Add(AcpiBridgeId);
        if ((mask & 0x02) != 0) result.Add(AcpiBridge1Id);
        return result;
    }

    /// <summary>True when any PCI device declares Clevo's subsystem vendor ID 0x1558.</summary>
    public static bool HasPciSignature()
    {
        using var os = new OsHardwareProvider();
        return os.GetClevoModelId() != 0;
    }

    public static string BuildSignature(IEnumerable<string> ids) =>
        string.Join(";", ids.Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase));

    public static IReadOnlyList<string> ParseSignature(string? signature) =>
        string.IsNullOrWhiteSpace(signature)
            ? []
            : signature.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
}

public sealed record HardwareEnvironmentReport(
    bool AcpiComplete,
    IReadOnlyList<string> MissingAcpiIds,
    IReadOnlyList<string> CurrentAcpiIds,
    IReadOnlyList<string> PreviousAcpiIds,
    bool PreviouslyComplete,
    bool HadPreviousSnapshot,
    bool ModelChanged,
    bool BoardChanged);

public static class HardwareEnvironment
{
    /// <summary>
    /// Compares the current probe result with the snapshot saved on the previous run. A missing
    /// ACPI device or a changed model/board means the user should be warned about changed hardware.
    /// </summary>
    public static HardwareEnvironmentReport Evaluate(
        HardwareCapabilities caps,
        string? previousModel,
        string? previousBoard,
        string? previousAcpiSignature)
    {
        var currentIds = ClevoHardware.PresentCoreAcpiIds(caps);
        var previousIds = ClevoHardware.ParseSignature(previousAcpiSignature)
            .Where(id => HardwareRulesNative.CoreIdIndex(id) >= 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        int currentMask = ClevoHardware.CoreMaskFromIds(currentIds);
        int previousMask = HardwareRulesNative.CoreMaskFromSignature(previousAcpiSignature);
        bool hadPreviousModel = !string.IsNullOrWhiteSpace(previousModel);
        bool hadPreviousBoard = !string.IsNullOrWhiteSpace(previousBoard);
        bool modelChanged = hadPreviousModel
                            && !string.IsNullOrWhiteSpace(caps.Model)
                            && !string.Equals(previousModel!.Trim(), caps.Model.Trim(), StringComparison.OrdinalIgnoreCase);
        bool boardChanged = hadPreviousBoard
                            && !string.IsNullOrWhiteSpace(caps.BoardName)
                            && !string.Equals(previousBoard!.Trim(), caps.BoardName.Trim(), StringComparison.OrdinalIgnoreCase);
        if (caps.HasLegacyClevoWmi || caps.HasLegacyClevoEc)
        {
            // Pre-DCHU platforms use CLEVO_GET WMI or the legacy EC ports instead of CLV0001/CLV0002.
            bool hadPrevious = !string.IsNullOrWhiteSpace(previousModel) ||
                !string.IsNullOrWhiteSpace(previousBoard) || !string.IsNullOrWhiteSpace(previousAcpiSignature);
            return new HardwareEnvironmentReport(
                AcpiComplete: !caps.AcpiQueryFailed,
                MissingAcpiIds: [],
                CurrentAcpiIds: currentIds,
                PreviousAcpiIds: previousIds,
                PreviouslyComplete: previousIds.Length > 0,
                HadPreviousSnapshot: hadPrevious,
                ModelChanged: modelChanged,
                BoardChanged: boardChanged);
        }
        var result = HardwareRulesNative.EvaluateEnvironment(currentMask, previousMask,
            hadPreviousModel, hadPreviousBoard, modelChanged, boardChanged);
        return new HardwareEnvironmentReport(
            AcpiComplete: !caps.AcpiQueryFailed && result.AcpiComplete != 0,
            MissingAcpiIds: ClevoHardware.CoreIdsFromMask(result.MissingMask),
            CurrentAcpiIds: currentIds,
            PreviousAcpiIds: previousIds,
            PreviouslyComplete: result.PreviouslyComplete != 0,
            HadPreviousSnapshot: result.HadSnapshot != 0,
            ModelChanged: modelChanged,
            BoardChanged: boardChanged);
    }
}
