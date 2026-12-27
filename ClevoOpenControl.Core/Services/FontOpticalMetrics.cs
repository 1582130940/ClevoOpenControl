// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ClevoOpenControl.Services;

/// <summary>Vertical metrics read from a TrueType/OpenType file's head, hhea and OS/2 tables.</summary>
public readonly record struct FontVerticalMetrics(
    int Ascent, int Descent, int TypoAscender, int TypoDescender, int CapHeight, int XHeight, int UnitsPerEm);

/// <summary>
/// Pure typographic metric math shared by the UI optical alignment helper and offline tests.
/// WinUI centres the font's natural line box (hhea ascent..descent); because Source Han Sans
/// has a much larger ascent than descent and its ink sits around the cap-height / x-height /
/// em-box centres, a line box centred by WinUI paints text visibly below the geometric
/// centre. The lift is computed from the font tables instead of per-control constants.
/// </summary>
public static class FontOpticalMetrics
{
    /// <summary>
    /// Midpoint of the natural line box (hhea ascent..descent) above the baseline, in em units.
    /// </summary>
    public static double LineCenterAboveBaselineEm(FontVerticalMetrics metrics) =>
        metrics.UnitsPerEm > 0 ? (metrics.Ascent + metrics.Descent) / 2.0 / metrics.UnitsPerEm : 0;

    /// <summary>
    /// Optical centre of mixed UI text above the baseline, in em units. The cap-height box,
    /// x-height box and typographic em box are averaged so Latin caps, lowercase and CJK
    /// ideographs share one balanced centre line. Falls back to the em box when the OS/2
    /// cap/x-height fields are unavailable.
    /// </summary>
    public static double InkCenterAboveBaselineEm(FontVerticalMetrics metrics)
    {
        if (metrics.UnitsPerEm <= 0) return 0;
        double emCenter = (metrics.TypoAscender + metrics.TypoDescender) / 2.0;
        if (metrics.CapHeight > 0 && metrics.XHeight > 0)
            return (metrics.CapHeight / 2.0 + metrics.XHeight / 2.0 + emCenter) / 3.0 / metrics.UnitsPerEm;
        return emCenter / metrics.UnitsPerEm;
    }

    /// <summary>
    /// Downward ink offset in em units: line-box centre minus optical ink centre. Positive
    /// values mean the ink sits below the line-box centre and should be lifted by this amount.
    /// </summary>
    public static double OffsetEm(FontVerticalMetrics metrics) =>
        LineCenterAboveBaselineEm(metrics) - InkCenterAboveBaselineEm(metrics);

    public static double OffsetEm(int ascent, int descent, int typoAscender, int typoDescender,
        int capHeight, int xHeight, int unitsPerEm) =>
        OffsetEm(new FontVerticalMetrics(ascent, descent, typoAscender, typoDescender, capHeight, xHeight, unitsPerEm));

    public static FontVerticalMetrics? ReadFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Read(stream);
        }
        catch { return null; }
    }

    /// <summary>Reads big-endian vertical metrics from the head, hhea and OS/2 tables of an sfnt font.</summary>
    public static FontVerticalMetrics? Read(Stream stream)
    {
        try
        {
            uint signature = ReadU32(stream);
            if (signature is not (0x00010000 or 0x4F54544F or 0x74727565)) return null;
            int tableCount = ReadU16(stream);
            Skip(stream, 6);
            var tables = new Dictionary<string, (uint Offset, uint Length)>(StringComparer.Ordinal);
            for (int i = 0; i < tableCount; i++)
            {
                string tag = Encoding.ASCII.GetString(ReadBytes(stream, 4));
                Skip(stream, 4);
                uint offset = ReadU32(stream);
                uint length = ReadU32(stream);
                tables[tag] = (offset, length);
            }
            if (!tables.TryGetValue("head", out var head) || head.Length < 54 ||
                !tables.TryGetValue("hhea", out var hhea) || hhea.Length < 8 ||
                !tables.TryGetValue("OS/2", out var os2) || os2.Length < 74) return null;
            stream.Position = head.Offset + 18;
            int unitsPerEm = ReadU16(stream);
            stream.Position = hhea.Offset + 4;
            int ascent = ReadS16(stream);
            int descent = ReadS16(stream);
            stream.Position = os2.Offset;
            int version = ReadU16(stream);
            stream.Position = os2.Offset + 68;
            int typoAscender = ReadS16(stream);
            int typoDescender = ReadS16(stream);
            int capHeight = 0, xHeight = 0;
            if (version >= 2 && os2.Length >= 90)
            {
                stream.Position = os2.Offset + 86;
                xHeight = ReadS16(stream);
                capHeight = ReadS16(stream);
            }
            if (unitsPerEm <= 0 || ascent <= descent) return null;
            return new FontVerticalMetrics(ascent, descent, typoAscender, typoDescender, capHeight, xHeight, unitsPerEm);
        }
        catch { return null; }
    }

    private static void Skip(Stream stream, int count)
    {
        if (stream.CanSeek) { stream.Position += count; return; }
        if (ReadBytes(stream, count).Length != count) throw new EndOfStreamException();
    }

    private static byte[] ReadBytes(Stream stream, int count)
    {
        var buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int chunk = stream.Read(buffer, read, count - read);
            if (chunk <= 0) throw new EndOfStreamException();
            read += chunk;
        }
        return buffer;
    }

    private static int ReadU16(Stream stream)
    {
        var b = ReadBytes(stream, 2);
        return (b[0] << 8) | b[1];
    }

    private static int ReadS16(Stream stream) => (short)ReadU16(stream);

    private static uint ReadU32(Stream stream)
    {
        var b = ReadBytes(stream, 4);
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }
}
