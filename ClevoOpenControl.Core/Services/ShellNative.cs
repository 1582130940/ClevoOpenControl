// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services;

/// <summary>Win32, GDI and GDI+ entry points used by the lightweight background shell.</summary>
internal static class ShellNative
{
    internal const int GwlExStyle = -20;
    internal const int WsPopup = unchecked((int)0x80000000);
    internal const int WsExLayered = 0x00080000;
    internal const int WsExTransparent = 0x00000020;
    internal const int WsExToolWindow = 0x00000080;
    internal const int WsExTopMost = 0x00000008;
    internal const int WsExNoActivate = 0x08000000;
    internal const uint SwpNoActivate = 0x0010;
    internal const int SwShowNoActivate = 4;
    internal const int SwHide = 0;
    internal const uint UlwAlpha = 0x00000002;
    internal const byte AcSrcOver = 0x00;
    internal const byte AcSrcAlpha = 0x01;
    internal const int ImageIcon = 1;
    internal const uint LrLoadFromFile = 0x0010;
    internal const uint LrDefaultSize = 0x0040;
    internal const int IdiApplication = 32512;
    internal const int MonitorDefaultToNearest = 2;
    internal const int MonitorDefaultToPrimary = 1;
    internal const int MdtEffectiveDpi = 0;
    internal const uint NimAdd = 0x0;
    internal const uint NimModify = 0x1;
    internal const uint NimDelete = 0x2;
    internal const uint NifMessage = 0x1;
    internal const uint NifIcon = 0x2;
    internal const uint NifTip = 0x4;
    internal const uint NifInfo = 0x10;
    internal const uint NiifInfo = 0x1;
    internal const uint MfString = 0x0;
    internal const uint MfChecked = 0x8;
    internal const uint MfSeparator = 0x800;
    internal const uint TpmRightButton = 0x2;
    internal const uint TpmReturnCmd = 0x100;
    internal const int WmApp = 0x8000;
    internal const int WmTrayIcon = WmApp + 1;
    internal const int WmShellAction = WmApp + 2;
    internal const int WmLockKey = WmApp + 3;
    internal const int WmNull = 0x0000;
    internal const int WmDestroy = 0x0002;
    internal const int WmTimer = 0x0113;
    internal const int WmKeyUp = 0x0101;
    internal const int WmSysKeyUp = 0x0105;
    internal const int NinSelect = 0x0400;
    internal const int NinKeysSelect = 0x0401;
    internal const int WmLButtonUp = 0x0202;
    internal const int WmLButtonDblClk = 0x0203;
    internal const int WmRButtonUp = 0x0205;
    internal const int WmContextMenu = 0x007B;
    internal const int WhKeyboardLl = 13;
    internal const uint LlkhfInjected = 0x10;

    internal delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    internal delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SIZE { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    // GDI+ interop
    [StructLayout(LayoutKind.Sequential)]
    internal struct GdiplusStartupInput
    {
        public uint GdiplusVersion;
        public IntPtr DebugEventCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RectF { public float X, Y, Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpRect { public int X, Y, Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BitmapData
    {
        public int Width;
        public int Height;
        public int Stride;
        public int PixelFormat;
        public IntPtr Scan0;
        public IntPtr Reserved;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern IntPtr CreateWindowExW(int exStyle, string className, string windowTitle, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] internal static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] internal static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] internal static extern void PostQuitMessage(int exitCode);
    [DllImport("user32.dll")] internal static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint elapse, IntPtr proc);
    [DllImport("user32.dll")] internal static extern bool KillTimer(IntPtr hwnd, UIntPtr id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern IntPtr LoadImageW(IntPtr instance, string name, int type, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] internal static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] internal static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] internal static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")] internal static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] internal static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] internal static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] internal static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] internal static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);
    [DllImport("user32.dll")] internal static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("shcore.dll")] internal static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SetWindowsHookExW(int idHook, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] internal static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] internal static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("gdi32.dll")] internal static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] internal static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] internal static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] internal static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] internal static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] internal static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdiplus.dll")] internal static extern int GdiplusStartup(out UIntPtr token, ref GdiplusStartupInput input, IntPtr output);
    [DllImport("gdiplus.dll")] internal static extern void GdiplusShutdown(UIntPtr token);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, IntPtr scan0, out IntPtr bitmap);
    [DllImport("gdiplus.dll")] internal static extern int GdipDisposeImage(IntPtr image);
    [DllImport("gdiplus.dll")] internal static extern int GdipGetImageGraphicsContext(IntPtr image, out IntPtr graphics);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteGraphics(IntPtr graphics);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetSmoothingMode(IntPtr graphics, int mode);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetPixelOffsetMode(IntPtr graphics, int mode);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetTextRenderingHint(IntPtr graphics, int hint);
    [DllImport("gdiplus.dll")] internal static extern int GdipGraphicsClear(IntPtr graphics, uint color);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateSolidFill(uint color, out IntPtr brush);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteBrush(IntPtr brush);
    [DllImport("gdiplus.dll")] internal static extern int GdipFillPath(IntPtr graphics, IntPtr brush, IntPtr path);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreatePath(int fillMode, out IntPtr path);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeletePath(IntPtr path);
    [DllImport("gdiplus.dll")] internal static extern int GdipStartPathFigure(IntPtr path);
    [DllImport("gdiplus.dll")] internal static extern int GdipClosePathFigure(IntPtr path);
    [DllImport("gdiplus.dll")] internal static extern int GdipAddPathLine(IntPtr path, float x1, float y1, float x2, float y2);
    [DllImport("gdiplus.dll")] internal static extern int GdipAddPathBezier(IntPtr path, float x1, float y1, float x2, float y2, float x3, float y3, float x4, float y4);
    [DllImport("gdiplus.dll")] internal static extern int GdipAddPathArc(IntPtr path, float x, float y, float width, float height, float startAngle, float sweepAngle);
    [DllImport("gdiplus.dll")] internal static extern int GdipGetPathWorldBounds(IntPtr path, out RectF bounds, IntPtr matrix, IntPtr pen);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateMatrix(out IntPtr matrix);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteMatrix(IntPtr matrix);
    [DllImport("gdiplus.dll")] internal static extern int GdipScaleMatrix(IntPtr matrix, float sx, float sy, int order);
    [DllImport("gdiplus.dll")] internal static extern int GdipTranslateMatrix(IntPtr matrix, float dx, float dy, int order);
    [DllImport("gdiplus.dll")] internal static extern int GdipTransformPath(IntPtr path, IntPtr matrix);
    [DllImport("gdiplus.dll")] internal static extern int GdipNewPrivateFontCollection(out IntPtr collection);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeletePrivateFontCollection(ref IntPtr collection);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] internal static extern int GdipPrivateAddFontFile(IntPtr collection, string filename);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] internal static extern int GdipCreateFontFamilyFromName(string name, IntPtr collection, out IntPtr family);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteFontFamily(IntPtr family);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateFont(IntPtr family, float emSize, int style, int unit, out IntPtr font);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteFont(IntPtr font);
    [DllImport("gdiplus.dll")] internal static extern int GdipGetFontHeight(IntPtr font, IntPtr graphics, out float height);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateStringFormat(int attr, short language, out IntPtr format);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteStringFormat(IntPtr format);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetStringFormatFlags(IntPtr format, int flags);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetStringFormatTrimming(IntPtr format, int trimming);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetStringFormatAlign(IntPtr format, int align);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetStringFormatLineAlign(IntPtr format, int align);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] internal static extern int GdipDrawString(IntPtr graphics, string text, int length, IntPtr font, ref RectF layoutRect, IntPtr format, IntPtr brush);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] internal static extern int GdipMeasureString(IntPtr graphics, string text, int length, IntPtr font, ref RectF layoutRect, IntPtr format, out RectF bounds, out int codepointsFitted, out int linesFilled);
    [DllImport("gdiplus.dll")] internal static extern int GdipBitmapLockBits(IntPtr bitmap, ref GpRect rect, int flags, int format, out BitmapData data);
    [DllImport("gdiplus.dll")] internal static extern int GdipBitmapUnlockBits(IntPtr bitmap, ref BitmapData data);

    [StructLayout(LayoutKind.Sequential)]
    internal struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }
}
