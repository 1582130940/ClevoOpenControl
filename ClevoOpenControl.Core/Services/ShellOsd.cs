// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using static ClevoOpenControl.Services.ShellNative;

namespace ClevoOpenControl.Services;

/// <summary>
/// Native GDI+ OSD for the background shell. It mirrors the WinUI OSD card layout (same
/// metrics, colours, Source Han Sans typeface and vector glyphs) while staying free of the
/// WinUI runtime, and presents premultiplied pixels through UpdateLayeredWindow so rounded
/// corners stay anti-aliased at every DPI and opacity percentage.
/// </summary>
internal sealed class ShellOsd : IDisposable
{
    private const int PixelFormat32bppParGB = 0x000E200B;
    private const int SmoothingModeAntiAlias = 4;
    private const int TextRenderingHintAntiAliasGridFit = 3;
    private const int PixelOffsetModeHighQuality = 2;
    private const int StringFormatFlagsNoWrap = 0x1000;
    private const int StringAlignmentNear = 0;
    private const int StringTrimmingEllipsisCharacter = 3;
    private const int UnitPixel = 2;
    private const int ImageLockModeRead = 1;
    private const int TimerFade = 1;
    private const int TimerHide = 2;

    private static readonly uint CardColor = Argb(255, 0x1A, 0x1E, 0x27);
    private static readonly uint BadgeColor = Argb(255, 0x0F, 0x6C, 0xBD);
    private static readonly uint BadgeDisabledColor = Argb(255, 0x6A, 0x70, 0x7A);
    private static readonly uint White = Argb(255, 255, 255, 255);
    private static readonly uint SubtitleColor = Argb(255, 0xB4, 0xBD, 0xCA);

    private static readonly double TextOpticalOffsetEm = LoadTextOpticalOffsetEm();

    private static readonly object ClassGate = new();
    private static readonly Dictionary<IntPtr, ShellOsd> Instances = new();
    private static WndProc? _wndProc;
    private static string? _className;

    private IntPtr _hwnd;
    private UIntPtr _gdiplusToken;
    private bool _gdiplusStarted;
    private IntPtr _families;
    private IntPtr _familyCn, _familyTw, _familyFallback;
    private IntPtr _measureBitmap, _measureGraphics;
    private IntPtr _memDc, _dib, _oldDib, _bits;
    private int _pixelWidth, _pixelHeight;
    private double _cardWidthDip = OsdLayout.InitialWidthDip, _cardHeightDip = OsdLayout.CardHeightDip;
    private int _opacityPercent = 50, _durationMs = 2000;
    private (int X, int Y, int Width, int Height) _place;
    private byte _alpha;
    private bool _visible;
    private double _fadeFrom, _fadeTo, _fadeDuration, _fadeElapsed;
    private long _fadeStartTick;
    private bool _fadeIn;
    private bool _fadeRunning;
    private bool _disposed;
    private bool _enabled = true;

    public IntPtr Hwnd => _hwnd;

    public ShellOsd() : this(createWindow: true) { }

    internal ShellOsd(bool createWindow)
    {
        if (!createWindow) return;
        _hwnd = CreateOsdWindow(this);
        if (_hwnd != IntPtr.Zero)
        {
            lock (Instances) Instances[_hwnd] = this;
            ApplyNoActivateStyle();
        }
    }

    private static uint Argb(byte a, byte r, byte g, byte b) => ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;

    /// <summary>Uses the bundled font's vertical metrics, matching UiFontService, with a stable fallback.</summary>
    private static double LoadTextOpticalOffsetEm()
    {
        string? font = Path.Combine(AppEnvironment.BaseDirectory, "Assets", "Fonts", "SourceHanSansCN-VF.ttf");
        return FontOpticalMetrics.ReadFile(font) is { } metrics ? FontOpticalMetrics.OffsetEm(metrics) : 0.0966667;
    }

    private static IntPtr CreateOsdWindow(ShellOsd owner)
    {
        lock (ClassGate)
        {
            if (_className is null)
            {
                _wndProc = OsdProc;
                IntPtr instance = GetModuleHandleW(null);
                string name = "ClevoOpenControl.ShellOsd." + Environment.ProcessId;
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                    hInstance = instance,
                    lpszClassName = name,
                };
                if (RegisterClassExW(ref wc) == 0) return IntPtr.Zero;
                _className = name;
            }
            IntPtr hwnd = CreateWindowExW(
                WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopMost,
                _className, string.Empty, WsPopup, -32000, -32000, 1, 1,
                IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (hwnd != IntPtr.Zero) lock (Instances) Instances[hwnd] = owner;
            return hwnd;
        }
    }

    private static IntPtr OsdProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        ShellOsd? osd;
        lock (Instances) Instances.TryGetValue(hwnd, out osd);
        if (osd is not null)
        {
            try
            {
                if (osd.HandleMessage(hwnd, msg, wParam, lParam)) return IntPtr.Zero;
            }
            catch (Exception ex) { AppEnvironment.Log("Shell OSD message failed", ex); }
        }
        if (msg == WmDestroy && osd is not null)
        {
            lock (Instances) Instances.Remove(hwnd);
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private bool HandleMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmTimer)
        {
            int id = (int)wParam;
            if (id == TimerFade)
            {
                OnFadeTick();
                return true;
            }
            if (id == TimerHide)
            {
                if (_visible) StartFade(_alpha, 0, OsdLayout.FadeOutMs, fadeIn: false);
                return true;
            }
            return false;
        }
        if (msg == WmLockKey)
        {
            int vk = (int)wParam;
            int bits = (int)lParam;
            var loc = LocalizationService.Instance;
            bool caps = (bits & 1) != 0, num = (bits & 2) != 0, scroll = (bits & 4) != 0;
            switch (vk)
            {
                case 0x14: Show(loc["Osd.CapsLock"], caps ? loc["Osd.On"] : loc["Osd.Off"], ShellOsdGlyph.OsdCaps, false); break;
                case 0x90: Show(loc["Osd.NumLock"], num ? loc["Osd.On"] : loc["Osd.Off"], ShellOsdGlyph.OsdNum, false); break;
                case 0x91: Show(loc["Osd.ScrollLock"], scroll ? loc["Osd.On"] : loc["Osd.Off"], ShellOsdGlyph.OsdScroll, false); break;
            }
            return true;
        }
        return false;
    }

    private void ApplyNoActivateStyle()
    {
        if (_hwnd == IntPtr.Zero) return;
        IntPtr style = GetWindowLongPtr(_hwnd, GwlExStyle);
        long value = style.ToInt64() | (long)(uint)(WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopMost);
        SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(value));
    }

    public void Configure(bool enabled, int opacityPercent, int durationMs)
    {
        _enabled = enabled;
        _opacityPercent = Math.Clamp(opacityPercent, 0, 100);
        _durationMs = Math.Max(1, durationMs);
        if (!_enabled || _opacityPercent <= 0) HideImmediate();
        else if (_visible && !_fadeRunning)
        {
            byte target = OsdGeometry.WindowAlpha(_opacityPercent);
            if (_alpha != target) StartFade(_alpha, target, OsdLayout.FadeInMs, fadeIn: true);
        }
    }

    /// <summary>Shows a notification; must be called on the shell UI thread.</summary>
    public void Show(string title, string subtitle, ShellOsdGlyph glyph, bool disabled)
    {
        if (_disposed || _hwnd == IntPtr.Zero || !_enabled || _opacityPercent <= 0) return;
        try
        {
            double scale = TargetScale(_hwnd);
            if (!RenderCard(title, subtitle, glyph, disabled, scale, out int pixelW, out int pixelH, out byte[] pixels)) return;
            if (!PlaceWindow(scale)) return;
            CopyPixelsToLayered(pixels, pixelW, pixelH);

            if (!_visible)
            {
                _alpha = 0;
                Present(_place, 0);
                ShowWindow(_hwnd, SwShowNoActivate);
                SetWindowPos(_hwnd, new IntPtr(-1), _place.X, _place.Y, _place.Width, _place.Height, SwpNoActivate);
                _visible = true;
                StartFade(0, OsdGeometry.WindowAlpha(_opacityPercent), OsdLayout.FadeInMs, fadeIn: true);
            }
            else
            {
                byte target = OsdGeometry.WindowAlpha(_opacityPercent);
                if (_fadeRunning && !_fadeIn) StartFade(_alpha, target, OsdLayout.FadeInMs, fadeIn: true);
                else if (_fadeRunning) _fadeTo = target;
                else Present(_place, _alpha);
            }
            KillTimer(_hwnd, (UIntPtr)TimerHide);
            SetTimer(_hwnd, (UIntPtr)TimerHide, (uint)Math.Max(1, _durationMs), IntPtr.Zero);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Shell OSD show failed", ex);
        }
    }

    /// <summary>
    /// Renders the complete OSD card into premultiplied BGRA pixels. Shared by Show and the
    /// offline rendering regression test; it does not touch the window or cursor.
    /// </summary>
    internal bool RenderCard(string title, string subtitle, ShellOsdGlyph glyph, bool disabled, double scale,
        out int pixelW, out int pixelH, out byte[] pixels)
    {
        pixelW = pixelH = 0;
        pixels = Array.Empty<byte>();
        EnsureGraphicsResources();
        if (_measureGraphics == IntPtr.Zero) return false;
        float titleSize = (float)(14 * scale), subtitleSize = (float)(12 * scale);
        IntPtr titleFont = CreateFont(titleSize, bold: false);
        IntPtr subtitleFont = CreateFont(subtitleSize, bold: false);
        IntPtr titleBrush = CreateBrush(White), subtitleBrush = CreateBrush(SubtitleColor);
        IntPtr badgeBrush = CreateBrush(disabled ? BadgeDisabledColor : BadgeColor);
        IntPtr cardBrush = CreateBrush(CardColor);
        IntPtr drawFormat = CreateDrawFormat();
        IntPtr measureFormat = CreateMeasureFormat();
        try
        {
            if (titleFont == IntPtr.Zero || subtitleFont == IntPtr.Zero || titleBrush == IntPtr.Zero ||
                subtitleBrush == IntPtr.Zero || badgeBrush == IntPtr.Zero || cardBrush == IntPtr.Zero ||
                drawFormat == IntPtr.Zero || measureFormat == IntPtr.Zero)
                return false;
            bool hasGlyph = glyph != ShellOsdGlyph.None;
            bool hasSubtitle = !string.IsNullOrEmpty(subtitle);
            float titleW = MeasureWidth(titleFont, measureFormat, title);
            float subtitleW = hasSubtitle ? MeasureWidth(subtitleFont, measureFormat, subtitle) : 0;
            double textWidthDip = Math.Max(titleW, subtitleW) / scale;
            double desiredDip = 14 + (hasGlyph ? 34 + 12 : 0) + textWidthDip + 14;
            var cardSize = OsdGeometry.ClampCardSize(desiredDip, OsdLayout.CardHeightDip);
            _cardWidthDip = cardSize.Width;
            _cardHeightDip = cardSize.Height;
            pixelW = Math.Max(1, (int)Math.Ceiling(cardSize.Width * scale));
            pixelH = Math.Max(1, (int)Math.Ceiling(cardSize.Height * scale));

            if (GdipCreateBitmapFromScan0(pixelW, pixelH, pixelW * 4, PixelFormat32bppParGB, IntPtr.Zero, out IntPtr bitmap) != 0 ||
                bitmap == IntPtr.Zero)
                return false;
            IntPtr graphics = IntPtr.Zero;
            try
            {
                if (GdipGetImageGraphicsContext(bitmap, out graphics) != 0 || graphics == IntPtr.Zero) return false;
                GdipSetSmoothingMode(graphics, SmoothingModeAntiAlias);
                GdipSetPixelOffsetMode(graphics, PixelOffsetModeHighQuality);
                GdipSetTextRenderingHint(graphics, TextRenderingHintAntiAliasGridFit);
                GdipGraphicsClear(graphics, 0);
                float cardW = pixelW, cardH = pixelH;
                DrawRoundRect(graphics, cardBrush, 0, 0, cardW, cardH, (float)(OsdLayout.CardCornerRadius * scale));
                if (hasGlyph)
                {
                    float badge = (float)(OsdLayout.IconBadgeSizeDip * scale);
                    float badgeX = (float)(OsdLayout.CardPaddingHorizontal * scale);
                    float badgeY = (cardH - badge) / 2;
                    DrawRoundRect(graphics, badgeBrush, badgeX, badgeY, badge, badge, (float)(OsdLayout.IconBadgeCornerRadius * scale));
                    DrawGlyph(graphics, glyph, disabled, badgeX, badgeY, badge, (float)scale);
                }
                float textX = (float)((hasGlyph ? OsdLayout.CardPaddingHorizontal + OsdLayout.IconBadgeSizeDip + OsdLayout.IconBadgeGap : OsdLayout.CardPaddingHorizontal) * scale);
                float textMaxW = Math.Max(1, cardW - textX - (float)(OsdLayout.CardPaddingHorizontal * scale));
                float titleLine = FontHeight(titleFont, graphics);
                float subLine = hasSubtitle ? FontHeight(subtitleFont, graphics) : 0;
                float gap = hasSubtitle ? 2f * (float)scale : 0;
                float total = titleLine + gap + subLine;
                float top = Math.Max(0, (cardH - total) / 2);
                float titleOptical = (float)(TextOpticalOffsetEm * 14 * scale);
                float subOptical = (float)(TextOpticalOffsetEm * 12 * scale);
                DrawText(graphics, titleBrush, titleFont, drawFormat, title, textX, top - titleOptical, textMaxW, titleLine + 2);
                if (hasSubtitle)
                    DrawText(graphics, subtitleBrush, subtitleFont, drawFormat, subtitle, textX, top + titleLine + gap - subOptical, textMaxW, subLine + 2);
                pixels = ReadBitmapPixels(bitmap, pixelW, pixelH);
                return pixels.Length == pixelW * pixelH * 4;
            }
            finally
            {
                if (graphics != IntPtr.Zero) GdipDeleteGraphics(graphics);
                if (bitmap != IntPtr.Zero) GdipDisposeImage(bitmap);
            }
        }
        finally
        {
            if (titleFont != IntPtr.Zero) GdipDeleteFont(titleFont);
            if (subtitleFont != IntPtr.Zero) GdipDeleteFont(subtitleFont);
            if (titleBrush != IntPtr.Zero) GdipDeleteBrush(titleBrush);
            if (subtitleBrush != IntPtr.Zero) GdipDeleteBrush(subtitleBrush);
            if (badgeBrush != IntPtr.Zero) GdipDeleteBrush(badgeBrush);
            if (cardBrush != IntPtr.Zero) GdipDeleteBrush(cardBrush);
            if (drawFormat != IntPtr.Zero) GdipDeleteStringFormat(drawFormat);
            if (measureFormat != IntPtr.Zero) GdipDeleteStringFormat(measureFormat);
        }
    }

    public void HideImmediate()
    {
        if (_hwnd == IntPtr.Zero) return;
        KillTimer(_hwnd, (UIntPtr)TimerFade);
        KillTimer(_hwnd, (UIntPtr)TimerHide);
        _fadeRunning = false;
        _visible = false;
        _alpha = 0;
        ShowWindow(_hwnd, SwHide);
    }

    private void StartFade(double from, double to, double milliseconds, bool fadeIn)
    {
        _fadeFrom = from;
        _fadeTo = to;
        _fadeDuration = Math.Max(1, milliseconds);
        _fadeElapsed = 0;
        _fadeIn = fadeIn;
        _fadeStartTick = Environment.TickCount64;
        _fadeRunning = true;
        _alpha = (byte)Math.Clamp((int)Math.Round(from), 0, 255);
        Present(_place, _alpha);
        SetTimer(_hwnd, (UIntPtr)TimerFade, 15, IntPtr.Zero);
    }

    private void OnFadeTick()
    {
        if (!_fadeRunning) return;
        _fadeElapsed = Environment.TickCount64 - _fadeStartTick;
        double t = Math.Clamp(_fadeElapsed / Math.Max(1, _fadeDuration), 0, 1);
        double eased = _fadeIn ? 1 - Math.Pow(1 - t, 3) : Math.Pow(t, 3);
        byte next = (byte)Math.Clamp((int)Math.Round(_fadeFrom + (_fadeTo - _fadeFrom) * eased), 0, 255);
        _alpha = next;
        Present(_place, next);
        if (t < 1) return;
        _fadeRunning = false;
        KillTimer(_hwnd, (UIntPtr)TimerFade);
        if (!_fadeIn)
        {
            _visible = false;
            ShowWindow(_hwnd, SwHide);
        }
    }

    private bool PlaceWindow(double scale)
    {
        IntPtr monitor = IntPtr.Zero;
        if (GetCursorPos(out var cursor)) monitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) monitor = MonitorFromPoint(new POINT(), MonitorDefaultToPrimary);
        if (monitor == IntPtr.Zero) return false;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(monitor, ref info)) return false;
        var work = new System.Drawing.Rectangle(info.rcWork.Left, info.rcWork.Top,
            info.rcWork.Right - info.rcWork.Left, info.rcWork.Bottom - info.rcWork.Top);
        _place = OsdGeometry.BottomCenter(work, _cardWidthDip, _cardHeightDip, scale);
        return _place.Width > 0 && _place.Height > 0;
    }

    private static double TargetScale(IntPtr hwnd)
    {
        IntPtr monitor = IntPtr.Zero;
        if (GetCursorPos(out var cursor)) monitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);
        if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0)
            return dpiX / 96.0;
        uint dpi = GetDpiForWindow(hwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private void EnsureGraphicsResources()
    {
        if (!_gdiplusStarted)
        {
            var input = new GdiplusStartupInput { GdiplusVersion = 1 };
            if (GdiplusStartup(out _gdiplusToken, ref input, IntPtr.Zero) != 0) return;
            _gdiplusStarted = true;
        }
        if (_families == IntPtr.Zero)
        {
            GdipNewPrivateFontCollection(out _families);
            if (_families != IntPtr.Zero)
            {
                string fonts = Path.Combine(AppEnvironment.BaseDirectory, "Assets", "Fonts");
                string cn = Path.Combine(fonts, "SourceHanSansCN-VF.ttf");
                string tw = Path.Combine(fonts, "SourceHanSansTW-VF.ttf");
                if (File.Exists(cn)) GdipPrivateAddFontFile(_families, cn);
                if (File.Exists(tw)) GdipPrivateAddFontFile(_families, tw);
                _familyCn = CreateFamily("Source Han Sans CN VF", _families);
                _familyTw = CreateFamily("Source Han Sans TW VF", _families);
                _familyFallback = CreateFamily("Microsoft YaHei UI", IntPtr.Zero);
                if (_familyFallback == IntPtr.Zero) _familyFallback = CreateFamily("Segoe UI", IntPtr.Zero);
            }
            else
            {
                _familyFallback = CreateFamily("Microsoft YaHei UI", IntPtr.Zero);
                if (_familyFallback == IntPtr.Zero) _familyFallback = CreateFamily("Segoe UI", IntPtr.Zero);
            }
        }
        if (_measureBitmap == IntPtr.Zero &&
            GdipCreateBitmapFromScan0(4, 4, 16, PixelFormat32bppParGB, IntPtr.Zero, out _measureBitmap) == 0 &&
            _measureBitmap != IntPtr.Zero)
        {
            GdipGetImageGraphicsContext(_measureBitmap, out _measureGraphics);
            if (_measureGraphics != IntPtr.Zero)
            {
                GdipSetTextRenderingHint(_measureGraphics, TextRenderingHintAntiAliasGridFit);
                GdipSetSmoothingMode(_measureGraphics, SmoothingModeAntiAlias);
            }
        }
    }

    private static IntPtr CreateFamily(string name, IntPtr collection) =>
        GdipCreateFontFamilyFromName(name, collection, out IntPtr family) == 0 ? family : IntPtr.Zero;

    private IntPtr CreateFont(float pixelSize, bool bold)
    {
        IntPtr family = IsTraditionalChinese() && _familyTw != IntPtr.Zero ? _familyTw
            : _familyCn != IntPtr.Zero ? _familyCn : _familyFallback;
        if (family == IntPtr.Zero) return IntPtr.Zero;
        return GdipCreateFont(family, pixelSize, bold ? 1 : 0, UnitPixel, out IntPtr font) == 0 ? font : IntPtr.Zero;
    }

    private static bool IsTraditionalChinese() =>
        string.Equals(LocalizationService.Instance.CurrentLanguage, "zh-Hant", StringComparison.OrdinalIgnoreCase);

    private static IntPtr CreateBrush(uint color) => GdipCreateSolidFill(color, out IntPtr brush) == 0 ? brush : IntPtr.Zero;

    private static IntPtr CreateMeasureFormat()
    {
        if (GdipCreateStringFormat(0, 0, out IntPtr format) != 0) return IntPtr.Zero;
        GdipSetStringFormatFlags(format, StringFormatFlagsNoWrap);
        return format;
    }

    private static IntPtr CreateDrawFormat()
    {
        if (GdipCreateStringFormat(0, 0, out IntPtr format) != 0) return IntPtr.Zero;
        GdipSetStringFormatFlags(format, StringFormatFlagsNoWrap);
        GdipSetStringFormatTrimming(format, StringTrimmingEllipsisCharacter);
        GdipSetStringFormatAlign(format, StringAlignmentNear);
        GdipSetStringFormatLineAlign(format, StringAlignmentNear);
        return format;
    }

    private float MeasureWidth(IntPtr font, IntPtr format, string text)
    {
        if (font == IntPtr.Zero || format == IntPtr.Zero || _measureGraphics == IntPtr.Zero || string.IsNullOrEmpty(text)) return 0;
        var layout = new RectF { X = 0, Y = 0, Width = 10000, Height = 200 };
        if (GdipMeasureString(_measureGraphics, text, text.Length, font, ref layout, format, out RectF bounds, out _, out _) != 0)
            return 0;
        return Math.Max(0, bounds.Width);
    }

    private static float FontHeight(IntPtr font, IntPtr graphics)
    {
        if (font == IntPtr.Zero || graphics == IntPtr.Zero) return 0;
        return GdipGetFontHeight(font, graphics, out float height) == 0 && height > 0 ? height : 0;
    }

    private void DrawText(IntPtr graphics, IntPtr brush, IntPtr font, IntPtr format, string text,
        float x, float y, float width, float height)
    {
        if (font == IntPtr.Zero || format == IntPtr.Zero || brush == IntPtr.Zero || string.IsNullOrEmpty(text)) return;
        var layout = new RectF { X = x, Y = y, Width = Math.Max(1, width), Height = Math.Max(1, height) };
        GdipDrawString(graphics, text, text.Length, font, ref layout, format, brush);
    }

    private static void DrawRoundRect(IntPtr graphics, IntPtr brush, float x, float y, float w, float h, float radius)
    {
        if (brush == IntPtr.Zero || w <= 0 || h <= 0) return;
        radius = Math.Min(radius, Math.Min(w, h) / 2);
        if (GdipCreatePath(0, out IntPtr path) != 0 || path == IntPtr.Zero) return;
        try
        {
            if (radius <= 0.01f)
            {
                GdipStartPathFigure(path);
                GdipAddPathLine(path, x, y, x + w, y);
                GdipAddPathLine(path, x + w, y, x + w, y + h);
                GdipAddPathLine(path, x + w, y + h, x, y + h);
                GdipAddPathLine(path, x, y + h, x, y);
                GdipClosePathFigure(path);
            }
            else
            {
                float d = radius * 2;
                GdipStartPathFigure(path);
                GdipAddPathLine(path, x + radius, y, x + w - radius, y);
                GdipAddPathArc(path, x + w - d, y, d, d, -90, 90);
                GdipAddPathLine(path, x + w, y + radius, x + w, y + h - radius);
                GdipAddPathArc(path, x + w - d, y + h - d, d, d, 0, 90);
                GdipAddPathLine(path, x + w - radius, y + h, x + radius, y + h);
                GdipAddPathArc(path, x, y + h - d, d, d, 90, 90);
                GdipAddPathLine(path, x, y + h - radius, x, y + radius);
                GdipAddPathArc(path, x, y, d, d, 180, 90);
                GdipClosePathFigure(path);
            }
            GdipFillPath(graphics, brush, path);
        }
        finally
        {
            GdipDeletePath(path);
        }
    }

    private static void DrawGlyph(IntPtr graphics, ShellOsdGlyph glyph, bool disabled, float badgeX, float badgeY, float badgeSize, float scale)
    {
        float icon = (float)(OsdLayout.IconSizeDip * scale);
        float boxX = badgeX + (badgeSize - icon) / 2;
        float boxY = badgeY + (badgeSize - icon) / 2;
        DrawOneGlyph(graphics, glyph, White, boxX, boxY, icon);
        if (disabled && glyph != ShellOsdGlyph.None) DrawOneGlyph(graphics, ShellOsdGlyph.Slash, White, boxX, boxY, icon);
    }

    private static void DrawOneGlyph(IntPtr graphics, ShellOsdGlyph glyph, uint color, float x, float y, float size)
    {
        if (ShellIconPaths.Get(glyph) is not { } info) return;
        IntPtr path = ShellSvgPath.BuildFit(info.Data, x, y, size);
        if (path == IntPtr.Zero) return;
        IntPtr brush = CreateBrush(color);
        try
        {
            if (brush != IntPtr.Zero) GdipFillPath(graphics, brush, path);
        }
        finally
        {
            if (brush != IntPtr.Zero) GdipDeleteBrush(brush);
            GdipDeletePath(path);
        }
    }

    private static byte[] ReadBitmapPixels(IntPtr bitmap, int width, int height)
    {
        var rect = new GpRect { X = 0, Y = 0, Width = width, Height = height };
        if (GdipBitmapLockBits(bitmap, ref rect, ImageLockModeRead, PixelFormat32bppParGB, out BitmapData data) != 0)
            return Array.Empty<byte>();
        try
        {
            byte[] pixels = new byte[width * height * 4];
            int stride = data.Stride;
            if (stride > 0)
            {
                for (int y = 0; y < height; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * stride), pixels, y * width * 4, width * 4);
            }
            else
            {
                int abs = -stride;
                for (int y = 0; y < height; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, (height - 1 - y) * abs), pixels, y * width * 4, width * 4);
            }
            return pixels;
        }
        finally
        {
            GdipBitmapUnlockBits(bitmap, ref data);
        }
    }

    private void CopyPixelsToLayered(byte[] pixels, int width, int height)
    {
        if (pixels.Length < width * height * 4) return;
        if (width != _pixelWidth || height != _pixelHeight || _memDc == IntPtr.Zero || _dib == IntPtr.Zero)
        {
            ReleaseDib();
            IntPtr screen = GetDC(IntPtr.Zero);
            _memDc = CreateCompatibleDC(screen);
            if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
            if (_memDc == IntPtr.Zero) return;
            var info = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0,
                },
            };
            _dib = CreateDIBSection(_memDc, ref info, 0, out _bits, IntPtr.Zero, 0);
            if (_dib == IntPtr.Zero || _bits == IntPtr.Zero)
            {
                ReleaseDib();
                return;
            }
            _oldDib = SelectObject(_memDc, _dib);
            _pixelWidth = width;
            _pixelHeight = height;
        }
        Marshal.Copy(pixels, 0, _bits, width * height * 4);
    }

    private void Present((int X, int Y, int Width, int Height) place, byte alpha)
    {
        if (_memDc == IntPtr.Zero || _dib == IntPtr.Zero) return;
        var dest = new POINT { X = place.X, Y = place.Y };
        var size = new SIZE { Width = place.Width, Height = place.Height };
        var src = new POINT();
        var blend = new BLENDFUNCTION
        {
            BlendOp = AcSrcOver,
            BlendFlags = 0,
            SourceConstantAlpha = alpha,
            AlphaFormat = AcSrcAlpha,
        };
        UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref dest, ref size, _memDc, ref src, 0, ref blend, UlwAlpha);
    }

    private void ReleaseDib()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldDib != IntPtr.Zero) SelectObject(_memDc, _oldDib);
            _oldDib = IntPtr.Zero;
        }
        if (_dib != IntPtr.Zero)
        {
            DeleteObject(_dib);
            _dib = IntPtr.Zero;
        }
        if (_memDc != IntPtr.Zero)
        {
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        _bits = IntPtr.Zero;
        _pixelWidth = _pixelHeight = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hwnd != IntPtr.Zero)
        {
            lock (Instances) Instances.Remove(_hwnd);
            KillTimer(_hwnd, (UIntPtr)TimerFade);
            KillTimer(_hwnd, (UIntPtr)TimerHide);
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        ReleaseDib();
        if (_measureGraphics != IntPtr.Zero) { GdipDeleteGraphics(_measureGraphics); _measureGraphics = IntPtr.Zero; }
        if (_measureBitmap != IntPtr.Zero) { GdipDisposeImage(_measureBitmap); _measureBitmap = IntPtr.Zero; }
        if (_familyCn != IntPtr.Zero) { GdipDeleteFontFamily(_familyCn); _familyCn = IntPtr.Zero; }
        if (_familyTw != IntPtr.Zero) { GdipDeleteFontFamily(_familyTw); _familyTw = IntPtr.Zero; }
        if (_familyFallback != IntPtr.Zero) { GdipDeleteFontFamily(_familyFallback); _familyFallback = IntPtr.Zero; }
        if (_families != IntPtr.Zero) { IntPtr collection = _families; GdipDeletePrivateFontCollection(ref collection); _families = IntPtr.Zero; }
        if (_gdiplusStarted) { GdiplusShutdown(_gdiplusToken); _gdiplusStarted = false; }
    }
}
