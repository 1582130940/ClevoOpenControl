// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Control Center 4.0 keyboard/light-bar AppSettings page-2 addresses and offsets shared by
/// the lighting backends and snapshot reader. Linear address = page * 256 + offset.
/// </summary>
internal static class LightingAppSettings
{
    internal const int PageSize = 256;
    internal const int PageBase = 2 * PageSize;

    internal const int Mode = 544;
    internal const int Speed = 546;
    internal const int Brightness = 547;
    internal const int Enabled = 592;
    internal const int SleepEnabled = 548;
    internal const int SleepTime = 549;

    internal const int BreatheStatus = 564;
    internal const int BreatheColor = 565;
    internal const int BlinkStatus = 568;
    internal const int BlinkColor = 569;
    internal const int RippleStatus = 560;
    internal const int RippleColor = 561;
    internal const int FnColor = 557;
    internal const int FadeStatus = 553;
    internal const int FadeColor = 554;

    internal const int DefaultColor = 593;
    internal const int LegacyZoneSlotBase = 596;
    internal const int LegacyLightBarEnabled = PageBase + 104;
    internal const int LegacyLightBarColor = PageBase + 105;
    internal const int PerKeyMatrix = DchuConstants.Addresses.PerKeyMatrix;
}
