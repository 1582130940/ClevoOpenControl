// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class TelemetryDetailsTests
{
    internal static void Run()
    {
        MemoryLabels();
        NvmeTemperatures();
        EdidDetails();
        SafeModeDetails();
    }

    private static void MemoryLabels()
    {
        Check(MemoryModuleLabels.Friendly("Controller0-ChannelA-DIMM1") == "DIMM A1",
            "Channel A DIMM1 must be shown as DIMM A1.");
        Check(MemoryModuleLabels.Friendly("Controller0-ChannelB-DIMM1") == "DIMM B1",
            "Channel B DIMM1 must be shown as DIMM B1.");
        Check(MemoryModuleLabels.Friendly("Channel B - DIMM 2") == "DIMM B2",
            "Channel/DIMM locator parsing must tolerate spacing.");
        Check(MemoryModuleLabels.Friendly("DIMM 0") == "DIMM 0" && MemoryModuleLabels.Friendly("") == "",
            "Unknown locators must stay unchanged and blank locators stay blank.");
    }

    private static void NvmeTemperatures()
    {
        var page = new byte[512];
        page[1] = 0x36; page[2] = 0x01; // composite 310 K = 36.85 C
        page[3] = 0x37; page[4] = 0x01; // sensor 1 311 K
        page[5] = 0x29; page[6] = 0x01; // sensor 2 297 K = 23.85 C
        Check(NvmeHealthParser.TryReadTemperatures(page, out var primary, out var second) &&
              System.Math.Abs(primary - 36.85) < 0.01 && second is double s && System.Math.Abs(s - 23.85) < 0.01,
            "NVMe SMART parsing must expose composite and second temperature sensors.");
        var single = new byte[512];
        single[1] = 0x36; single[2] = 0x01;
        Check(NvmeHealthParser.TryReadTemperatures(single, out primary, out second) &&
              second is null && System.Math.Abs(primary - 36.85) < 0.01,
            "A single NVMe sensor must not invent a second temperature.");
        Check(!NvmeHealthParser.TryReadTemperatures(new byte[4], out _, out _),
            "Short NVMe SMART pages must be rejected.");
    }

    private static void EdidDetails()
    {
        byte[] edid = System.Convert.FromHexString(
            "00FFFFFFFFFFFF004D10A6150000000009220104A5271878030F95AE5243B026" +
            "0F505400000001010101010101010101010101010101E0F700A0F060F4903020" +
            "360084F210000018000000100000000000000000000000000000000000100000" +
            "000000000000000000000000000000FC004C5131383044314A5730310A20017C");
        Check(EdidParser.TryParse(edid, out var info) && info.HasData &&
              info.VendorId == "SHP" && info.VendorName == "Sharp" && info.ProductCode == "15A6" &&
              info.Model == "LQ180D1JW01" && info.ManufactureWeek == 9 && info.ManufactureYear == 2024 &&
              info.WidthMm == 388 && info.HeightMm == 242 &&
              info.DiagonalInch is double diagonal && System.Math.Abs(diagonal - 18.0) < 0.1 &&
              info.PreferredWidth == 3840 && info.PreferredHeight == 2400 && info.AspectRatio == "16:10" &&
              info.PixelDensity is double ppi && System.Math.Abs(ppi - 252) < 1 &&
              info.Gamma is double gamma && System.Math.Abs(gamma - 2.2) < 0.001 &&
              !info.HasDpms && info.DigitalInput == true && info.BitsPerChannel == 8 &&
              info.InputInterface == "DisplayPort" && info.EdidVersion == "1.4",
            "EDID parsing must decode the internal panel identity and display parameters.");
        Check(!EdidParser.TryParse(edid.AsSpan(0, 64).ToArray(), out _) &&
              !EdidParser.TryParse([0, 1, 2, 3, 4, 5, 6, 7], out _),
            "Invalid or short EDID data must be rejected.");
    }

    private static void SafeModeDetails()
    {
        Check(AppEnvironment.IsSafeMode, "Tests must run in safe mode.");
        var info = DisplayInfoService.GetDisplayInfo();
        Check(info.HasData && info.DisplayName == SafeModeData.DisplayPanelName && info.PreferredWidth > 0,
            "Safe mode must provide synthetic display details without reading hardware.");
        Check(SafeModeData.CreateSystemInfo().MeFirmware?.Length > 0,
            "Safe mode must provide synthetic ME firmware information.");
        Check(JedecVendorRegistry.Normalize("80AD") == "SK Hynix" &&
              JedecVendorRegistry.Normalize("0x80CE") == "Samsung" &&
              JedecVendorRegistry.Normalize("AD80") == "SK Hynix" &&
              JedecVendorRegistry.Normalize("0000") == string.Empty &&
              JedecVendorRegistry.Normalize("Unknown") == string.Empty,
            "JEDEC vendor registry must decode standard/byte-swapped IDs and ignore placeholders.");
        Check(DisplayInfoService.GetAllActiveDisplays().Count > 0,
            "Active display enumerator must provide synthetic panel data in safe mode.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new System.InvalidOperationException(message);
    }
}
