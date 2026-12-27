// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using static ClevoOpenControl.Services.ShellNative;

namespace ClevoOpenControl.Services;

/// <summary>
/// Minimal SVG path parser feeding GDI+ GraphicsPath for the background shell's OSD glyphs.
/// Supports the absolute/relative M L H V C S Q T A Z commands used by the Fluent icon table.
/// </summary>
internal static class ShellSvgPath
{
    private sealed class Reader(string data)
    {
        private readonly string _data = data;
        private int _index;

        public bool End => _index >= _data.Length;

        public char Peek()
        {
            SkipSeparators();
            return _index < _data.Length ? _data[_index] : '\0';
        }

        public bool Command(out char command)
        {
            SkipSeparators();
            if (_index < _data.Length && char.IsLetter(_data[_index]))
            {
                command = _data[_index++];
                return true;
            }
            command = '\0';
            return false;
        }

        public float Number()
        {
            SkipSeparators();
            int start = _index;
            if (_index < _data.Length && (_data[_index] == '+' || _data[_index] == '-')) _index++;
            bool dot = false;
            while (_index < _data.Length)
            {
                char c = _data[_index];
                if (char.IsDigit(c)) { _index++; continue; }
                if (c == '.' && !dot) { dot = true; _index++; continue; }
                if (c is 'e' or 'E')
                {
                    _index++;
                    if (_index < _data.Length && (_data[_index] == '+' || _data[_index] == '-')) _index++;
                    continue;
                }
                break;
            }
            if (_index == start) return 0;
            return float.TryParse(_data.AsSpan(start, _index - start), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
                ? value : 0;
        }

        private void SkipSeparators()
        {
            while (_index < _data.Length && (_data[_index] == ' ' || _data[_index] == ',' || _data[_index] == '\n' ||
                _data[_index] == '\r' || _data[_index] == '\t'))
                _index++;
        }
    }

    /// <summary>Builds a GDI+ path fitted into a square destination box (FitInk semantics).</summary>
    public static IntPtr BuildFit(string data, float boxX, float boxY, float boxSize)
    {
        IntPtr path = Parse(data);
        if (path == IntPtr.Zero) return IntPtr.Zero;
        if (GdipGetPathWorldBounds(path, out RectF bounds, IntPtr.Zero, IntPtr.Zero) != 0 ||
            bounds.Width <= 0 || bounds.Height <= 0)
            return path;
        float scale = Math.Min(boxSize / bounds.Width, boxSize / bounds.Height);
        float cx = bounds.X + bounds.Width / 2;
        float cy = bounds.Y + bounds.Height / 2;
        float dx = boxX + boxSize / 2 - cx * scale;
        float dy = boxY + boxSize / 2 - cy * scale;
        if (Math.Abs(scale - 1) > 0.0001f || Math.Abs(dx) > 0.0001f || Math.Abs(dy) > 0.0001f)
        {
            if (GdipCreateMatrix(out IntPtr matrix) == 0)
            {
                GdipScaleMatrix(matrix, scale, scale, 1);
                GdipTranslateMatrix(matrix, dx, dy, 1);
                GdipTransformPath(path, matrix);
                GdipDeleteMatrix(matrix);
            }
        }
        return path;
    }

    public static IntPtr Parse(string data)
    {
        if (string.IsNullOrWhiteSpace(data) || GdipCreatePath(1, out IntPtr path) != 0) return IntPtr.Zero;
        var reader = new Reader(data);
        char command = '\0';
        float x = 0, y = 0, startX = 0, startY = 0;
        float lastCubicX = 0, lastCubicY = 0;
        float lastQuadX = 0, lastQuadY = 0;
        char previous = '\0';
        bool figureOpen = false;

        while (!reader.End)
        {
            if (reader.Command(out char next)) command = next;
            else if (command == '\0') break;

            bool relative = char.IsLower(command);
            char op = char.ToUpperInvariant(command);
            switch (op)
            {
                case 'M':
                {
                    float nx = reader.Number() + (relative ? x : 0);
                    float ny = reader.Number() + (relative ? y : 0);
                    if (figureOpen) GdipClosePathFigure(path);
                    GdipStartPathFigure(path);
                    figureOpen = true;
                    x = startX = nx;
                    y = startY = ny;
                    command = relative ? 'l' : 'L';
                    previous = 'M';
                    break;
                }
                case 'L':
                {
                    float nx = reader.Number() + (relative ? x : 0);
                    float ny = reader.Number() + (relative ? y : 0);
                    GdipAddPathLine(path, x, y, nx, ny);
                    x = nx; y = ny;
                    previous = 'L';
                    break;
                }
                case 'H':
                {
                    float nx = reader.Number() + (relative ? x : 0);
                    GdipAddPathLine(path, x, y, nx, y);
                    x = nx;
                    previous = 'L';
                    break;
                }
                case 'V':
                {
                    float ny = reader.Number() + (relative ? y : 0);
                    GdipAddPathLine(path, x, y, x, ny);
                    y = ny;
                    previous = 'L';
                    break;
                }
                case 'C':
                {
                    float x1 = reader.Number() + (relative ? x : 0);
                    float y1 = reader.Number() + (relative ? y : 0);
                    float x2 = reader.Number() + (relative ? x : 0);
                    float y2 = reader.Number() + (relative ? y : 0);
                    float nx = reader.Number() + (relative ? x : 0);
                    float ny = reader.Number() + (relative ? y : 0);
                    GdipAddPathBezier(path, x, y, x1, y1, x2, y2, nx, ny);
                    lastCubicX = x2; lastCubicY = y2;
                    x = nx; y = ny;
                    previous = 'C';
                    break;
                }
                case 'S':
                {
                    float x1 = previous is 'C' or 'S' ? 2 * x - lastCubicX : x;
                    float y1 = previous is 'C' or 'S' ? 2 * y - lastCubicY : y;
                    float x2 = reader.Number() + (relative ? x : 0);
                    float y2 = reader.Number() + (relative ? y : 0);
                    float nx = reader.Number() + (relative ? x : 0);
                    float ny = reader.Number() + (relative ? y : 0);
                    GdipAddPathBezier(path, x, y, x1, y1, x2, y2, nx, ny);
                    lastCubicX = x2; lastCubicY = y2;
                    x = nx; y = ny;
                    previous = 'S';
                    break;
                }
                case 'Q':
                {
                    float qx = reader.Number() + (relative ? x : 0);
                    float qy = reader.Number() + (relative ? y : 0);
                    float nx = reader.Number() + (relative ? x : 0);
                    float ny = reader.Number() + (relative ? y : 0);
                    AddQuadratic(path, x, y, qx, qy, nx, ny);
                    lastQuadX = qx; lastQuadY = qy;
                    x = nx; y = ny;
                    previous = 'Q';
                    break;
                }
                case 'T':
                {
                    float qx = previous is 'Q' or 'T' ? 2 * x - lastQuadX : x;
                    float qy = previous is 'Q' or 'T' ? 2 * y - lastQuadY : y;
                    float nx = reader.Number() + (relative ? x : 0);
                    float ny = reader.Number() + (relative ? y : 0);
                    AddQuadratic(path, x, y, qx, qy, nx, ny);
                    lastQuadX = qx; lastQuadY = qy;
                    x = nx; y = ny;
                    previous = 'T';
                    break;
                }
                case 'A':
                {
                    float rx = reader.Number();
                    float ry = reader.Number();
                    _ = reader.Number(); // x-axis rotation; all bundled OSD glyphs use zero.
                    bool largeArc = reader.Number() != 0;
                    bool sweep = reader.Number() != 0;
                    float nx = reader.Number() + (relative ? x : 0);
                    float ny = reader.Number() + (relative ? y : 0);
                    AddArc(path, x, y, Math.Abs(rx), Math.Abs(ry), largeArc, sweep, nx, ny);
                    x = nx; y = ny;
                    previous = 'A';
                    break;
                }
                case 'Z':
                {
                    if (figureOpen)
                    {
                        GdipClosePathFigure(path);
                        figureOpen = false;
                    }
                    x = startX; y = startY;
                    previous = 'Z';
                    break;
                }
                default:
                    return path;
            }
        }
        if (figureOpen) GdipClosePathFigure(path);
        return path;
    }

    private static void AddQuadratic(IntPtr path, float x0, float y0, float qx, float qy, float x, float y)
    {
        float c1x = x0 + 2f / 3f * (qx - x0);
        float c1y = y0 + 2f / 3f * (qy - y0);
        float c2x = x + 2f / 3f * (qx - x);
        float c2y = y + 2f / 3f * (qy - y);
        GdipAddPathBezier(path, x0, y0, c1x, c1y, c2x, c2y, x, y);
    }

    private static void AddArc(IntPtr path, float x1, float y1, float rx, float ry, bool largeArc, bool sweep, float x2, float y2)
    {
        if (rx <= 0.0001f || ry <= 0.0001f || (Math.Abs(x1 - x2) < 0.0001f && Math.Abs(y1 - y2) < 0.0001f))
        {
            GdipAddPathLine(path, x1, y1, x2, y2);
            return;
        }
        double dx = (x1 - x2) / 2.0;
        double dy = (y1 - y2) / 2.0;
        double rx2 = rx * rx, ry2 = ry * ry;
        double lambda = dx * dx / rx2 + dy * dy / ry2;
        if (lambda > 1)
        {
            double factor = Math.Sqrt(lambda);
            rx = (float)(rx * factor);
            ry = (float)(ry * factor);
            rx2 = rx * rx;
            ry2 = ry * ry;
        }
        double numerator = Math.Max(0, rx2 * ry2 - rx2 * dy * dy - ry2 * dx * dx);
        double denominator = rx2 * dy * dy + ry2 * dx * dx;
        double coef = (largeArc == sweep ? -1 : 1) * Math.Sqrt(denominator <= 0 ? 0 : numerator / denominator);
        double cxp = coef * rx * dy / ry;
        double cyp = -coef * ry * dx / rx;
        double cx = cxp + (x1 + x2) / 2.0;
        double cy = cyp + (y1 + y2) / 2.0;
        double ux = (dx - cxp) / rx;
        double uy = (dy - cyp) / ry;
        double vx = (-dx - cxp) / rx;
        double vy = (-dy - cyp) / ry;
        double start = Math.Atan2(uy, ux) * 180.0 / Math.PI;
        double delta = Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy) * 180.0 / Math.PI;
        if (!sweep && delta > 0) delta -= 360;
        else if (sweep && delta < 0) delta += 360;
        GdipAddPathArc(path, (float)(cx - rx), (float)(cy - ry), rx * 2, ry * 2, (float)start, (float)delta);
    }
}
