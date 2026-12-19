// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services;

/// <summary>
/// Synthetic sample values used only in safe mode. Safe mode is a UI preview/demo mode and must
/// never expose the real machine model, board, CPU/GPU names, serial numbers or OS build.
/// Names intentionally mirror the generic "Safe mode CPU" style instead of vendor branding.
/// </summary>
public static class SafeModeData
{
    public const string Model = "Safe mode notebook";
    public const string BoardName = "Safe mode board";
    public const string BoardVendor = "Safe mode";
    public const string CpuName = "Safe mode CPU";
    public const string GpuName = "Safe mode GPU";
    public const string IntegratedGpuName = "Safe mode GPU";
    public const string NpuName = "Safe mode NPU";
    public const string DisplayPanelName = "Safe mode panel";
    public const int BrightnessPercent = 80;
    public const int VolumePercent = 50;
    public const double BlueLightPercent = 0;

    public static SystemInfoSnapshot CreateSystemInfo() => new()
    {
        Manufacturer = "Safe mode",
        ProductName = Model,
        Family = "Notebook",
        Sku = "SAFE-MODE",
        BiosVendor = "Safe mode",
        BiosVersion = "1.00.00",
        BiosDate = "2024-01-01",
        EcFirmware = "1.00.00",
        SerialNumber = "SAFE-MODE",
        Uuid = "SAFE-MODE",
        BoardManufacturer = BoardVendor,
        BoardProduct = BoardName,
        BoardVersion = "1.0",
        BoardSerial = "SAFE-MODE",
        CpuName = CpuName,
        GpuNames = GpuName,
        OsVersion = "Windows 11 Safe mode (SAFE)",
        AcpiBridges = "AcpiBridge 1.0.0.9 · AcpiBridge1 7.0.67.0",
        DchuDll = "Safe mode",
        Model = Model,
    };
}
