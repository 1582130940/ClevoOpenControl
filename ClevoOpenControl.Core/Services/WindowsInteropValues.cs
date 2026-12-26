// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace ClevoOpenControl.Services;

/// <summary>Device interface class and property GUIDs shared by PnP, registry and power helpers.</summary>
public static class WindowsGuids
{
    public static readonly Guid DisplayClass = new("4d36e968-e325-11ce-bfc1-08002be10318");
    public const string DisplayClassRegistryPath =
        @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    public static readonly Guid DeviceFmtId = new("a45c254e-df1c-4efd-8020-67d146a850e0");
}

/// <summary>Named Win32 window, style, swap-flag and DWM constants shared by UI plumbing.</summary>
public static class WindowsNative
{
    public const int GwlStyle = -16;
    public const int GwlExStyle = -20;

    public const int WsSysMenu = 0x00080000;
    public const int WsMaximizeBox = 0x00010000;
    public const int WsMinimizeBox = 0x00020000;
    public const int WsCaption = 0x00C00000;
    public const int WsThickFrame = 0x00040000;
    public const int WsBorder = 0x00800000;
    public const int WsPopup = unchecked((int)0x80000000);

    public const int WsExToolWindow = 0x00000080;
    public const int WsExNoActivate = 0x08000000;
    public const int WsExTransparent = 0x00000020;
    public const int WsExLayered = 0x00080000;
    public const int WsExAppWindow = 0x00040000;

    public const uint LwaAlpha = 0x00000002;
    public const uint SwpNoSize = 0x0001;
    public const uint SwpNoMove = 0x0002;
    public const uint SwpNoZOrder = 0x0004;
    public const uint SwpNoActivate = 0x0010;
    public const uint SwpFramechanged = 0x0020;
    public const uint SwpFlagsNoActivate = SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFramechanged;
    public const int SwShowNoActivate = 4;

    public const uint MonitorDefaultToNearest = 2;
    public const uint MonitorDefaultToPrimary = 1;
    public const int MdtEffectiveDpi = 0;

    public const int DwmwaNcRenderingPolicy = 2;
    public const int DwmwaTransitionsForcedisabled = 3;
    public const int DwmwaCloak = 13;
    public const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    public const int DwmwaUseImmersiveDarkMode = 20;
    public const int DwmwaWindowCornerPreference = 33;
    public const int DwmwaBorderColor = 34;
    public const int DwmNcRenderingDisabled = 1;
    public const int DwmNcRenderingEnabled = 2;
    public const int DwmWindowCornerRound = 2;
    public const int DwmWindowCornerDoNotRound = 1;
    public const int DwmColorNone = unchecked((int)0xFFFFFFFE);

    public const int GclpHcursor = -12;
    public const int IdcArrow = 32512;
    public const uint MbOk = 0x00000000;
    public const uint MbIconWarning = 0x00000030;
    public const uint MbIconInformation = 0x00000040;
}
