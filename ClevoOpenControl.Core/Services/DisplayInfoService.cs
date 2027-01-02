// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

/// <summary>Read-only identity and EDID details for the internal display panel.</summary>
public sealed record DisplayDetailInfo
{
    public bool HasData { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string VendorId { get; init; } = string.Empty;
    public string VendorName { get; init; } = string.Empty;
    public string ProductCode { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public string Serial { get; init; } = string.Empty;
    public int? ManufactureWeek { get; init; }
    public int? ManufactureYear { get; init; }
    public int WidthMm { get; init; }
    public int HeightMm { get; init; }
    public double? DiagonalInch { get; init; }
    public int PreferredWidth { get; init; }
    public int PreferredHeight { get; init; }
    public int PreferredRefreshRate { get; init; }
    public double? PixelDensity { get; init; }
    public string AspectRatio { get; init; } = string.Empty;
    public double? Gamma { get; init; }
    public bool DpmsStandby { get; init; }
    public bool DpmsSuspend { get; init; }
    public bool DpmsOff { get; init; }
    public bool? DigitalInput { get; init; }
    public int? BitsPerChannel { get; init; }
    public string InputInterface { get; init; } = string.Empty;
    public string EdidVersion { get; init; } = string.Empty;
    public string DisplayId => VendorId.Length > 0 && ProductCode.Length > 0 ? VendorId + ProductCode : string.Empty;
    public bool HasDpms => DpmsStandby || DpmsSuspend || DpmsOff;
}

/// <summary>Parses the first 128-byte EDID block without touching hardware or the display driver.</summary>
public static class EdidParser
{
    public static bool TryParse(byte[]? edid, out DisplayDetailInfo info)
    {
        info = new DisplayDetailInfo();
        if (edid is null || edid.Length < 128) return false;
        ReadOnlySpan<byte> data = edid;
        if (data[0] != 0x00 || data[1] != 0xFF || data[2] != 0xFF || data[3] != 0xFF ||
            data[4] != 0xFF || data[5] != 0xFF || data[6] != 0xFF || data[7] != 0x00)
            return false;

        string vendorId = DecodeManufacturer(data[8], data[9]);
        string productCode = $"{data[10] | (data[11] << 8):X4}";
        uint numericSerial = (uint)(data[12] | (data[13] << 8) | (data[14] << 16) | (data[15] << 24));
        string serial = numericSerial is 0 or uint.MaxValue ? string.Empty : numericSerial.ToString();
        int week = data[16] is >= 1 and <= 54 ? data[16] : 0;
        int year = data[17] >= 10 && 1990 + data[17] <= DateTime.UtcNow.Year + 1 ? 1990 + data[17] : 0;

        int widthMm = data[21] * 10;
        int heightMm = data[22] * 10;
        double? gamma = data[23] != 0xFF ? (data[23] + 100) / 100.0 : null;
        bool digital = (data[20] & 0x80) != 0;
        int? bitsPerChannel = null;
        string inputInterface = string.Empty;
        if (digital)
        {
            bitsPerChannel = ((data[20] >> 4) & 0x07) switch
            {
                1 => 6, 2 => 8, 3 => 10, 4 => 12, 5 => 14, 6 => 16, _ => null,
            };
            inputInterface = (data[20] & 0x0F) switch
            {
                1 => "DVI",
                2 or 3 => "HDMI",
                5 => "DisplayPort",
                _ => string.Empty,
            };
        }

        string model = string.Empty;
        string serialText = string.Empty;
        int prefWidth = 0, prefHeight = 0, prefHBlank = 0, prefVBlank = 0, prefClockKhz = 0;
        int prefWidthMm = 0, prefHeightMm = 0;
        for (int i = 0; i < 4; i++)
        {
            int offset = 54 + i * 18;
            if (offset + 18 > data.Length) break;
            if (data[offset] != 0 || data[offset + 1] != 0)
            {
                if (prefWidth == 0)
                {
                    prefClockKhz = (data[offset] | (data[offset + 1] << 8)) * 10;
                    prefWidth = data[offset + 2] | ((data[offset + 4] & 0xF0) << 4);
                    prefHBlank = data[offset + 3] | ((data[offset + 4] & 0x0F) << 8);
                    prefHeight = data[offset + 5] | ((data[offset + 7] & 0xF0) << 4);
                    prefVBlank = data[offset + 6] | ((data[offset + 7] & 0x0F) << 8);
                    prefWidthMm = data[offset + 12] | ((data[offset + 14] & 0xF0) << 4);
                    prefHeightMm = data[offset + 13] | ((data[offset + 14] & 0x0F) << 8);
                }
                continue;
            }
            byte tag = data[offset + 3];
            if (tag is 0xFC or 0xFF or 0xFE)
            {
                string text = DecodeDescriptorText(data.Slice(offset + 5, 13));
                if (tag == 0xFC) model = text;
                else if (tag == 0xFF && serialText.Length == 0) serialText = text;
            }
        }

        // The detailed timing descriptor carries millimetre precision; the basic EDID
        // size field is rounded to centimetres, so prefer the descriptor when present.
        if (prefWidthMm > 0 && prefHeightMm > 0)
        {
            widthMm = prefWidthMm;
            heightMm = prefHeightMm;
        }
        double? diagonal = widthMm > 0 && heightMm > 0
            ? Math.Sqrt(widthMm * widthMm + heightMm * heightMm) / 25.4
            : null;
        double? ppi = diagonal is > 0.1 && prefWidth > 0 && prefHeight > 0
            ? Math.Sqrt((double)prefWidth * prefWidth + (double)prefHeight * prefHeight) / Math.Round(diagonal.Value, 1)
            : null;
        string aspect = Aspect(prefWidth, prefHeight);
        int refresh = 0;
        int totalH = prefWidth + prefHBlank, totalV = prefHeight + prefVBlank;
        if (prefClockKhz > 0 && totalH > 0 && totalV > 0)
        {
            int hz = (int)Math.Round(prefClockKhz * 1000.0 / ((double)totalH * totalV));
            if (hz is > 1 and <= 1000) refresh = hz;
        }
        if (serial.Length == 0) serial = serialText;

        info = new DisplayDetailInfo
        {
            HasData = true,
            VendorId = vendorId,
            VendorName = VendorName(vendorId),
            ProductCode = productCode,
            Model = model,
            Serial = serial,
            ManufactureWeek = week > 0 ? week : null,
            ManufactureYear = year > 0 ? year : null,
            WidthMm = widthMm,
            HeightMm = heightMm,
            DiagonalInch = diagonal,
            PreferredWidth = prefWidth,
            PreferredHeight = prefHeight,
            PreferredRefreshRate = refresh,
            PixelDensity = ppi,
            AspectRatio = aspect,
            Gamma = gamma,
            DpmsStandby = (data[24] & 0x80) != 0,
            DpmsSuspend = (data[24] & 0x40) != 0,
            DpmsOff = (data[24] & 0x20) != 0,
            DigitalInput = digital,
            BitsPerChannel = bitsPerChannel,
            InputInterface = inputInterface,
            EdidVersion = data[18] > 0 ? $"{data[18]}.{data[19]}" : string.Empty,
        };
        return true;
    }

    private static string DecodeManufacturer(byte high, byte low)
    {
        int raw = (high << 8) | low;
        int a = (raw >> 10) & 0x1F, b = (raw >> 5) & 0x1F, c = raw & 0x1F;
        if (a is < 1 or > 26 || b is < 1 or > 26 || c is < 1 or > 26) return string.Empty;
        return string.Concat((char)('A' + a - 1), (char)('A' + b - 1), (char)('A' + c - 1));
    }

    private static string DecodeDescriptorText(ReadOnlySpan<byte> bytes)
    {
        var builder = new StringBuilder(bytes.Length);
        foreach (byte value in bytes)
        {
            if (value is 0 or 0x0A) break;
            if (value is >= 0x20 and <= 0x7E) builder.Append((char)value);
        }
        return builder.ToString().Trim();
    }

    private static string Aspect(int width, int height)
    {
        if (width <= 0 || height <= 0) return string.Empty;
        if (width * 10 == height * 16) return "16:10";
        if (width * 9 == height * 16) return "16:9";
        if (width * 3 == height * 4) return "4:3";
        if (width * 2 == height * 3) return "3:2";
        if (width * 9 == height * 21) return "21:9";
        int a = width, b = height;
        while (b != 0) { int t = a % b; a = b; b = t; }
        return $"{width / a}:{height / a}";
    }

    private static string VendorName(string id) => id.ToUpperInvariant() switch
    {
        "SHP" => "Sharp",
        "AUO" => "AU Optronics",
        "BOE" => "BOE",
        "LGD" => "LG Display",
        "CMN" => "Chimei Innolux",
        "INX" => "Innolux",
        "CSO" => "CSOT",
        "SDC" or "SEC" => "Samsung",
        "IVO" => "InfoVision",
        "CPT" => "Chunghwa Picture Tubes",
        "HSD" => "HannStar",
        "TMA" => "TopMatch",
        _ => id,
    };
}

public static class DisplayInfoService
{
    /// <summary>Returns decoded EDID and live mode details for every active internal and external display.</summary>
    public static List<DisplayDetailInfo> GetAllActiveDisplays()
    {
        if (AppEnvironment.IsSafeMode) return [CreateSafeModeInfo()];
        var results = new List<DisplayDetailInfo>();
        try
        {
            var targets = DisplayModeService.FindAllActiveDisplays();
            var internalDisplay = DisplayModeService.FindInternalDisplay(activeOnly: false);
            if (internalDisplay is not null && !targets.Any(d =>
                    (!string.IsNullOrWhiteSpace(d.DevicePath) &&
                     d.DevicePath.Equals(internalDisplay.DevicePath, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(d.FriendlyName) &&
                     d.FriendlyName.Equals(internalDisplay.FriendlyName, StringComparison.OrdinalIgnoreCase))))
            {
                targets.Add(internalDisplay);
            }
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var display in targets)
            {
                byte[]? edid = ReadEdid(display.DevicePath, display.FriendlyName);
                EdidParser.TryParse(edid, out var parsed);
                string friendly = display.FriendlyName.Trim();
                string model = parsed.Model.Length > 0 ? parsed.Model : friendly;
                string displayName = parsed.VendorName.Length > 0 && model.Length > 0 &&
                                     !model.StartsWith(parsed.VendorName, StringComparison.OrdinalIgnoreCase)
                    ? $"{parsed.VendorName} {model}"
                    : model.Length > 0 ? model : parsed.DisplayId;
                string dedupKey = parsed.DisplayId.Length > 0 ? parsed.DisplayId : displayName;
                if (!string.IsNullOrWhiteSpace(dedupKey) && !seenIds.Add(dedupKey)) continue;
                int prefWidth = parsed.PreferredWidth > 0 ? parsed.PreferredWidth : display.PreferredMode?.Width ?? display.Signal?.Width ?? 0;
                int prefHeight = parsed.PreferredHeight > 0 ? parsed.PreferredHeight : display.PreferredMode?.Height ?? display.Signal?.Height ?? 0;
                int refresh = display.Signal?.RefreshRate > 0
                    ? display.Signal.RefreshRate
                    : parsed.PreferredRefreshRate > 0 ? parsed.PreferredRefreshRate : display.PreferredMode?.RefreshRate ?? 0;
                if (parsed.HasData || displayName.Length > 0 || prefWidth > 0)
                {
                    results.Add(parsed with
                    {
                        HasData = true,
                        DisplayName = displayName,
                        Model = model,
                        PreferredWidth = prefWidth,
                        PreferredHeight = prefHeight,
                        PreferredRefreshRate = refresh,
                        PixelDensity = parsed.PixelDensity ?? PixelDensity(prefWidth, prefHeight, parsed.DiagonalInch),
                        AspectRatio = parsed.AspectRatio.Length > 0 ? parsed.AspectRatio : Aspect(prefWidth, prefHeight),
                    });
                }
            }
            if (results.Count == 0)
            {
                var single = GetDisplayInfo();
                if (single.HasData) results.Add(single);
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Active display enumeration failed", ex);
        }
        return results;
    }

    public static DisplayDetailInfo GetDisplayInfo()
    {
        if (AppEnvironment.IsSafeMode) return CreateSafeModeInfo();
        try
        {
            var display = DisplayModeService.FindInternalDisplay(activeOnly: true)
                          ?? DisplayModeService.FindInternalDisplay(activeOnly: false);
            if (display is null) return new DisplayDetailInfo();
            var snapshot = DisplayModeService.ReadSnapshotFor(display);
            byte[]? edid = ReadEdid(display.DevicePath, display.FriendlyName);
            EdidParser.TryParse(edid, out var parsed);
            string friendly = display.FriendlyName.Trim();
            string model = parsed.Model.Length > 0 ? parsed.Model : friendly;
            string displayName = parsed.VendorName.Length > 0 && model.Length > 0
                ? $"{parsed.VendorName} {model}"
                : friendly.Length > 0 ? friendly : model.Length > 0 ? model : parsed.DisplayId;
            int prefWidth = parsed.PreferredWidth > 0 ? parsed.PreferredWidth : snapshot.PreferredMode?.Width ?? snapshot.Width;
            int prefHeight = parsed.PreferredHeight > 0 ? parsed.PreferredHeight : snapshot.PreferredMode?.Height ?? snapshot.Height;
            int refresh = parsed.PreferredRefreshRate > 0
                ? parsed.PreferredRefreshRate
                : snapshot.PreferredMode?.RefreshRate ?? snapshot.RefreshRate;
            return parsed with
            {
                HasData = parsed.HasData || displayName.Length > 0,
                DisplayName = displayName,
                Model = model,
                PreferredWidth = prefWidth,
                PreferredHeight = prefHeight,
                PreferredRefreshRate = refresh,
                PixelDensity = parsed.PixelDensity ?? PixelDensity(prefWidth, prefHeight, parsed.DiagonalInch),
                AspectRatio = parsed.AspectRatio.Length > 0 ? parsed.AspectRatio : Aspect(prefWidth, prefHeight),
            };
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Display information probe failed", ex);
            return new DisplayDetailInfo();
        }
    }

    private static double? PixelDensity(int width, int height, double? diagonal)
    {
        if (diagonal is not > 0.1 || width <= 0 || height <= 0) return null;
        return Math.Sqrt((double)width * width + (double)height * height) / Math.Round(diagonal.Value, 1);
    }

    private static string Aspect(int width, int height)
    {
        if (width <= 0 || height <= 0) return string.Empty;
        if (width * 10 == height * 16) return "16:10";
        if (width * 9 == height * 16) return "16:9";
        if (width * 3 == height * 4) return "4:3";
        if (width * 2 == height * 3) return "3:2";
        if (width * 9 == height * 21) return "21:9";
        int a = width, b = height;
        while (b != 0) { int t = a % b; a = b; b = t; }
        return $"{width / a}:{height / a}";
    }

    private static byte[]? ReadEdid(string? devicePath, string friendlyName)
    {
        try
        {
            const string prefix = @"\\?\DISPLAY#";
            if (!string.IsNullOrWhiteSpace(devicePath) && devicePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var parts = devicePath.Split('#');
                if (parts.Length >= 3)
                {
                    string id = parts[1], instance = parts[2];
                    using var key = Registry.LocalMachine.OpenSubKey(
                        $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{id}\{instance}\Device Parameters");
                    if (key?.GetValue("EDID") is byte[] bytes && EdidParser.TryParse(bytes, out _))
                        return bytes;
                }
            }
            using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY");
            if (root is null) return null;
            foreach (string id in root.GetSubKeyNames())
            {
                using var idKey = root.OpenSubKey(id);
                if (idKey is null) continue;
                foreach (string instance in idKey.GetSubKeyNames())
                {
                    using var infoKey = idKey.OpenSubKey(instance + @"\Device Parameters");
                    if (infoKey?.GetValue("EDID") is not byte[] bytes || !EdidParser.TryParse(bytes, out var parsed)) continue;
                    if (friendlyName.Length > 0 &&
                        (string.Equals(parsed.Model, friendlyName, StringComparison.OrdinalIgnoreCase) ||
                         parsed.DisplayName.Equals(friendlyName, StringComparison.OrdinalIgnoreCase)))
                        return bytes;
                }
            }
        }
        catch { }
        return null;
    }

    private static DisplayDetailInfo CreateSafeModeInfo() => new()
    {
        HasData = true,
        DisplayName = SafeModeData.DisplayPanelName,
        VendorId = "SAF",
        VendorName = "Safe mode",
        ProductCode = "0001",
        Model = SafeModeData.DisplayPanelName,
        ManufactureWeek = 9,
        ManufactureYear = 2024,
        WidthMm = 340,
        HeightMm = 220,
        DiagonalInch = 16.0,
        PreferredWidth = 2560,
        PreferredHeight = 1600,
        PreferredRefreshRate = 165,
        PixelDensity = 189,
        AspectRatio = "16:10",
        Gamma = 2.2,
        DigitalInput = true,
        BitsPerChannel = 8,
        InputInterface = "DisplayPort",
        EdidVersion = "1.4",
    };
}
