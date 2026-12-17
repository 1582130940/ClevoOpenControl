// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

/// <summary>Identifies the two Clevo Insyde AcpiBridge devices declared by the bundled driver INF files.</summary>
public static class ClevoHardware
{
    public const string AcpiBridgeId = @"ACPI\CLV0001";
    public const string AcpiBridge1Id = @"ACPI\CLV0002";

    public static IReadOnlyList<string> CoreAcpiIds { get; } = [AcpiBridgeId, AcpiBridge1Id];

    public static bool DeviceExists(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{deviceId}");
            return key is not null;
        }
        catch { return false; }
    }

    public static IReadOnlyList<string> GetMissingCoreAcpiIds(IEnumerable<string> presentIds)
    {
        var present = new HashSet<string>(presentIds, StringComparer.OrdinalIgnoreCase);
        return CoreAcpiIds.Where(id => !present.Contains(id)).ToArray();
    }

    public static IReadOnlyList<string> PresentCoreAcpiIds(HardwareCapabilities caps) =>
        caps.AcpiDevices
            .Select(d => d.DeviceId)
            .Where(id => CoreAcpiIds.Contains(id, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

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
        var missingIds = ClevoHardware.GetMissingCoreAcpiIds(currentIds);
        var previousIds = ClevoHardware.ParseSignature(previousAcpiSignature)
            .Where(id => ClevoHardware.CoreAcpiIds.Contains(id, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        bool hadSnapshot = !string.IsNullOrWhiteSpace(previousModel)
                           || !string.IsNullOrWhiteSpace(previousBoard)
                           || previousIds.Length > 0;
        bool previouslyComplete = ClevoHardware.GetMissingCoreAcpiIds(previousIds).Count == 0 && previousIds.Length > 0;
        bool modelChanged = !string.IsNullOrWhiteSpace(previousModel)
                            && !string.IsNullOrWhiteSpace(caps.Model)
                            && !string.Equals(previousModel.Trim(), caps.Model.Trim(), StringComparison.OrdinalIgnoreCase);
        bool boardChanged = !string.IsNullOrWhiteSpace(previousBoard)
                            && !string.IsNullOrWhiteSpace(caps.BoardName)
                            && !string.Equals(previousBoard.Trim(), caps.BoardName.Trim(), StringComparison.OrdinalIgnoreCase);

        return new HardwareEnvironmentReport(
            AcpiComplete: missingIds.Count == 0,
            MissingAcpiIds: missingIds,
            CurrentAcpiIds: currentIds,
            PreviousAcpiIds: previousIds,
            PreviouslyComplete: previouslyComplete,
            HadPreviousSnapshot: hadSnapshot,
            ModelChanged: modelChanged,
            BoardChanged: boardChanged);
    }
}
