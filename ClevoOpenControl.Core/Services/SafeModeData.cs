// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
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
    public const string IntegratedGpuName = "Safe mode iGPU";
    public const string NpuName = "Safe mode NPU";
    public const string DisplayPanelName = "Safe mode panel";
    public const int BrightnessPercent = 80;
    public const int VolumePercent = 50;
    public const double BlueLightPercent = 0;

    public static BatteryDetailedInfo CreateBatteryDetails() => new()
    {
        Percent = 69,
        StatusText = "OnAc",
        IsOnAc = true,
        CurrentCapacityWh = 68.0,
        FullChargeCapacityWh = 98.6,
        DesignCapacityWh = 99.5,
        ChargeRateW = 0,
        DischargeRateW = 0,
        VoltageV = 15.18,
        HealthPercent = 99.1,
        HealthState = BatteryHealthState.Healthy,
        CycleCount = 128,
        ManufactureDate = new DateTime(2024, 3, 18),
        Manufacturer = "Example",
        Model = "BAT",
        DeviceName = "BAT",
        SerialNumber = "SAFE-MODE",
        UniqueId = "SAFE-MODEBAT",
        Chemistry = "LiON",
    };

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
        MeFirmware = "19.0.11.2289",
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
