// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;
using Row = ClevoOpenControl.Services.Hardware.OsHardwareProvider.BatteryRow;

namespace ClevoOpenControl.Tests;

internal static class BatteryDataTests
{
    internal static void Run()
    {
        PairByPackAndInstance();
        RejectUnrelatedRows();
        PreservePartialReadings();
        SeparateVoltageAndCapacitySources();
        KeepHealthAboveDesign();
    }

    private static void PairByPackAndInstance()
    {
        var info = OsHardwareProvider.BuildBatteryDetails(
            [new Row { ["DeviceID"] = "Pack-B", ["EstimatedChargeRemaining"] = 45, ["DesignVoltage"] = 12000 },
             new Row { ["DeviceID"] = "Pack-A", ["EstimatedChargeRemaining"] = 99 }],
            [new Row { ["InstanceName"] = "BAT-A", ["Voltage"] = 7000, ["Charging"] = true },
             new Row { ["InstanceName"] = "bat-B", ["Voltage"] = 10000, ["RemainingCapacity"] = 24000 }],
            [new Row { ["InstanceName"] = "BAT-A", ["UniqueID"] = "Pack-A", ["DesignedCapacity"] = 50000 },
             new Row { ["InstanceName"] = " BAT-B ", ["UniqueID"] = "pack-b", ["DesignedCapacity"] = 60000,
                 ["Manufacturer"] = "Maker", ["SerialNumber"] = "B123" }],
            [new Row { ["InstanceName"] = "BAT-B", ["FullChargedCapacity"] = 54000 },
             new Row { ["InstanceName"] = "BAT-A", ["FullChargedCapacity"] = 30000 }],
            [new Row { ["InstanceName"] = "BAT-A", ["CycleCount"] = 800 },
             new Row { ["InstanceName"] = "BAT-B", ["CycleCount"] = 42 }]);
        if (info == null || info.Percent != 45 || info.VoltageV != 10 || info.IsCharging ||
            info.CurrentCapacityWh != 24 || info.DesignCapacityWh != 60 || info.FullChargeCapacityWh != 54 ||
            info.DesignCapacityMah != 5000 || info.FullChargeCapacityMah != 4500 || info.CycleCount != 42 ||
            info.Manufacturer != "Maker" || info.SerialNumber != "B123" ||
            info.HealthPercent != 90 || info.HealthState != BatteryHealthState.Healthy)
            throw new Exception("Battery rows must follow the selected pack, not each class's first record");
    }

    private static void RejectUnrelatedRows()
    {
        var info = OsHardwareProvider.BuildBatteryDetails(
            [new Row { ["PNPDeviceID"] = @"ACPI\BAT\1", ["EstimatedChargeRemaining"] = 0 }],
            [new Row { ["InstanceName"] = @"acpi\bat\1_0", ["ChargeRate"] = 0 }],
            [new Row { ["InstanceName"] = @"ACPI\BAT\10_0", ["DesignedCapacity"] = 60000 }],
            [new Row { ["InstanceName"] = @"ACPI\BAT\1_1", ["FullChargedCapacity"] = 50000 }],
            [new Row { ["CycleCount"] = 900 }]);
        if (info == null || info.Percent != 0 || info.ChargeRateW != 0 || info.CycleCount != null ||
            info.DesignCapacityWh != null || info.FullChargeCapacityWh != null || info.HealthState != BatteryHealthState.Unknown)
            throw new Exception("Unrelated, unkeyed or prefix-matched records must not fill missing battery fields");

        info = OsHardwareProvider.BuildBatteryDetails(
            [new Row { ["DeviceID"] = "A", ["Name"] = "Same model" }],
            [new Row { ["InstanceName"] = "BAT-B", ["Voltage"] = 14000 }],
            [new Row { ["InstanceName"] = "BAT-B", ["UniqueID"] = "B", ["DeviceName"] = "Same model" }], [], []);
        if (info == null || info.UniqueId != "A" || info.VoltageV != null)
            throw new Exception("Even a single different pack of the same model cannot be used as a fallback");

        info = OsHardwareProvider.BuildBatteryDetails(
            [new Row { ["EstimatedChargeRemaining"] = 38 }],
            [new Row { ["InstanceName"] = "Other", ["Voltage"] = 15000 }], [], [], []);
        if (info == null || info.Percent != 38 || info.VoltageV != null)
            throw new Exception("A single anonymous record does not prove battery identity");

        info = OsHardwareProvider.BuildBatteryDetails(
            [new Row { ["DeviceID"] = "New" }],
            [new Row { ["InstanceName"] = "Slot", ["Tag"] = 1, ["Voltage"] = 10000 }],
            [new Row { ["InstanceName"] = "Slot", ["Tag"] = 2, ["UniqueID"] = "New", ["DesignedCapacity"] = 50000 }],
            [new Row { ["InstanceName"] = "Slot", ["Tag"] = 2, ["FullChargedCapacity"] = 45000 }],
            [new Row { ["InstanceName"] = "Slot", ["Tag"] = 1, ["CycleCount"] = 800 }]);
        if (info == null || info.VoltageV != null || info.CycleCount != null || info.HealthPercent != 90 ||
            info.HealthState != BatteryHealthState.Unknown)
            throw new Exception("A reused battery slot must not carry over readings from the previous pack");
    }

    private static void PreservePartialReadings()
    {
        if (OsHardwareProvider.BuildBatteryDetails([], [], [], [], []) != null)
            throw new Exception("An empty snapshot must not invent a battery");
        var info = OsHardwareProvider.BuildBatteryDetails([],
            [new Row { ["InstanceName"] = "X", ["Voltage"] = uint.MaxValue, ["RemainingCapacity"] = 0,
                ["ChargeRate"] = -1, ["DischargeRate"] = 2500, ["Discharging"] = true }],
            [new Row { ["InstanceName"] = "X", ["DesignedCapacity"] = "invalid", ["Chemistry"] = "LION",
                ["SerialNumber"] = " 123 ", ["ManufactureDate"] = "not a date" }], [],
            [new Row { ["InstanceName"] = "X", ["CycleCount"] = 700 }]);
        if (info == null || info.Percent != null || info.VoltageV != null || info.CurrentCapacityWh != 0 ||
            info.ChargeRateW != null || info.DischargeRateW != 2.5 || info.StatusText != "Discharging" ||
            info.DesignCapacityWh != null || info.SerialNumber != "123" || info.Chemistry != "LION" ||
            info.ManufactureDate != null || info.HealthPercent != null || info.HealthState != BatteryHealthState.Replace)
            throw new Exception("A missing Win32 row or bad field must not discard independent data");
    }

    private static void SeparateVoltageAndCapacitySources()
    {
        var info = OsHardwareProvider.BuildBatteryDetails(
            [new Row { ["DeviceID"] = "X", ["EstimatedChargeRemaining"] = 101, ["DesignVoltage"] = 12000 }],
            [], [], [new Row { ["InstanceName"] = "X", ["FullChargedCapacity"] = 48000 }], []);
        if (info == null || info.Percent != null || info.VoltageV != null || info.FullChargeCapacityWh != 48 ||
            info.DesignCapacityWh != null || info.DesignCapacityMah != null || info.HealthPercent != null)
            throw new Exception("Full charge and rated voltage are not substitutes for design capacity and live voltage");

        info = OsHardwareProvider.BuildBatteryDetails([], [new Row { ["InstanceName"] = "X", ["Voltage"] = 10000 }],
            [new Row { ["InstanceName"] = "X", ["DesignedCapacity"] = 60000 }], [], []);
        if (info == null || info.VoltageV != 10 || info.DesignCapacityWh != 60 || info.DesignCapacityMah != null)
            throw new Exception("Live voltage must never be used to infer the design mAh");
    }

    private static void KeepHealthAboveDesign()
    {
        var info = OsHardwareProvider.BuildBatteryDetails(
            [new Row { ["DeviceID"] = "X", ["PNPDeviceID"] = "X", ["EstimatedChargeRemaining"] = 70, ["DesignVoltage"] = 12000 }],
            [new Row { ["InstanceName"] = "X", ["PowerOnline"] = true }],
            [new Row { ["InstanceName"] = "X", ["UniqueID"] = "X", ["DesignedCapacity"] = 95456 }],
            [new Row { ["InstanceName"] = "X", ["FullChargedCapacity"] = 98618 }],
            [new Row { ["InstanceName"] = "X", ["CycleCount"] = 10 }]);
        if (info?.HealthPercent is not double health || Math.Abs(health - 103.3125) > 0.0001 ||
            info.HealthState != BatteryHealthState.Healthy)
            throw new Exception("A Clevo battery reporting more than its design capacity lost its true health percentage");
    }
}
