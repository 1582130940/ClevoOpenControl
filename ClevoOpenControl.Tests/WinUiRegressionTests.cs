// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClevoOpenControl.Tests;

/// <summary>
/// Offline source-level checks for the WinUI control templates and layout rules that
/// regressed during the migration to WinUI 3. These tests never construct pages or
/// windows and never touch the desktop, hardware or DCHU.
/// </summary>
internal static class WinUiRegressionTests
{
    private static int CountIn(string text, string value) => text.CountOccurrences(value);

    private static int CountOccurrences(this string text, string value)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0) { count++; index += value.Length; }
        return count;
    }

    private static readonly string Root = FindRoot();

    internal static void Run()
    {
        ToggleSwitchHasThumbPart();
        CompactControlsOverrideWinUiDefaults();
        RoundedInputOutlinesUseSingleStroke();
        CoreServiceContracts();
        SwatchTemplatePreservesBackground();
        CardHeaderSpacingIsConsistent();
        DashboardMeasuresResponsiveLayout();
        BorderlessWindowsSuppressDwmFrame();
        SettingsDropdownsPersistOffUiThread();
        HiddenPagesRefreshLanguageOnNavigate();
        LightingSlidersRestoreTicks();
        ChargeModeCardsHaveSpacing();
        LightingPreviewsCoalesceRendering();
        LightingPreviewGeometryAndLightThemeFollowFluent();
        NavigationAndGpuManagementFollowFluent();
        MotionFollowsWinUiGuidelines();
        TelemetryDetailsAndDisplayInfoAreWired();
        AdditionalControlContracts();
        ProcessGroupingContracts();
        SharedActionPolicyContracts();
        IconAssetsUseFluentOutlines();
        IconSvgSupport();
        BundledFontContracts();
        IconsAndTimersShareOnePipeline();
        SharedRangesAndLayoutAreCentralized();
        SpdxLicenseHeadersPresent();
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ClevoOpenControl.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Repository root not found");
    }

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { Root }.Concat(parts).ToArray()));

    private static bool FileExists(params string[] parts) =>
        File.Exists(Path.Combine(new[] { Root }.Concat(parts).ToArray()));

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string Block(string text, string start, string end = "</Style>")
    {
        int index = text.IndexOf(start, StringComparison.Ordinal);
        Check(index >= 0, $"Missing block: {start}");
        int finish = text.IndexOf(end, index, StringComparison.Ordinal);
        Check(finish > index, $"Unterminated block: {start}");
        return text[index..finish];
    }

    private static void ToggleSwitchHasThumbPart()
    {
        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        string template = Block(shared, "<Style TargetType=\"ToggleSwitch\">");
        Check(template.Contains("<Thumb x:Name=\"SwitchThumb\"", StringComparison.Ordinal),
            "The compact ToggleSwitch template must keep the SwitchThumb Thumb part; ToggleSwitch ignores pointer input without it.");
    }

    private static void CompactControlsOverrideWinUiDefaults()
    {
        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        string checkbox = Block(shared, "<Style TargetType=\"CheckBox\"");
        string radio = Block(shared, "<Style TargetType=\"RadioButton\"");
        Check(checkbox.Contains("Property=\"MinWidth\" Value=\"0\"", StringComparison.Ordinal),
            "The implicit CheckBox style must clear the 120 px WinUI MinWidth that leaves wide gaps in process rows.");
        Check(radio.Contains("Property=\"MinWidth\" Value=\"0\"", StringComparison.Ordinal),
            "The implicit RadioButton style must clear the 120 px WinUI MinWidth.");

        string combo = Block(shared, "<Style TargetType=\"ComboBox\"");
        Check(combo.Contains("ScrollViewer.IsHorizontalRailEnabled\" Value=\"False\"", StringComparison.Ordinal),
            "ComboBox dropdowns must disable the horizontal rail.");
        Check(combo.Contains("ScrollViewer.HorizontalScrollMode\" Value=\"Disabled\"", StringComparison.Ordinal),
            "ComboBox dropdowns must disable horizontal scrolling.");
        Check(combo.Contains("<Setter Property=\"Padding\" Value=\"12,0,0,0\" />", StringComparison.Ordinal) &&
              combo.Contains("<Setter Property=\"VerticalAlignment\" Value=\"Center\" />", StringComparison.Ordinal) &&
              combo.Contains("<Setter Property=\"VerticalContentAlignment\" Value=\"Center\" />", StringComparison.Ordinal),
            "ComboBox content must be vertically centered with symmetric vertical padding and default center alignment.");

        string slider = Block(shared, "<Style x:Key=\"AppSliderStyle\" TargetType=\"Slider\">");
        foreach (string part in new[]
                 {
                     "HorizontalTemplate", "VerticalTemplate", "HorizontalTrackRect", "HorizontalDecreaseRect",
                     "VerticalTrackRect", "VerticalDecreaseRect", "HorizontalThumb", "VerticalThumb",
                     "BottomTickBar", "TopTickBar", "HorizontalInlineTickBar", "LeftTickBar", "RightTickBar",
                     "VerticalInlineTickBar",
                 })
            Check(slider.Contains($"x:Name=\"{part}\"", StringComparison.Ordinal),
                $"The Slider template is missing the {part} part.");
        Check(shared.Contains("<Style TargetType=\"Slider\" BasedOn=\"{StaticResource AppSliderStyle}\" />", StringComparison.Ordinal) &&
              shared.Contains("x:Key=\"PercentSliderStyle\"", StringComparison.Ordinal) &&
              !slider.Contains("Storyboard", StringComparison.Ordinal) &&
              !slider.Contains("DoubleAnimation", StringComparison.Ordinal),
            "The Slider template must not animate the thumb.");
        Check(!slider.Contains(".Opacity", StringComparison.Ordinal) &&
              slider.Contains("Target=\"HorizontalThumb.Background\" Value=\"{ThemeResource SliderThumbHoverBrush}\"", StringComparison.Ordinal) &&
              slider.Contains("Target=\"VerticalThumb.Background\" Value=\"{ThemeResource SliderThumbHoverBrush}\"", StringComparison.Ordinal) &&
              slider.Contains("Target=\"HorizontalThumb.Background\" Value=\"{ThemeResource SliderThumbPressedBrush}\"", StringComparison.Ordinal) &&
              slider.Contains("Target=\"VerticalThumb.Background\" Value=\"{ThemeResource SliderThumbPressedBrush}\"", StringComparison.Ordinal) &&
              !slider.Contains("AccentFillColorSecondaryBrush", StringComparison.Ordinal) &&
              !slider.Contains("AccentFillColorTertiaryBrush", StringComparison.Ordinal),
            "Slider states must not dim the root or thumb with opacity or translucent accent brushes; hover, pressed and disabled thumbs must use opaque state brushes.");
        foreach (string target in new[]
                 {
                     "HorizontalThumb.Background", "VerticalThumb.Background",
                 })
            Check(slider.Contains($"Target=\"{target}\"", StringComparison.Ordinal),
                $"The Slider disabled state must apply an opaque brush to {target}.");
        Check(slider.Contains("<Ellipse Fill=\"{TemplateBinding Background}\" />", StringComparison.Ordinal) &&
              !slider.Contains("<Ellipse Fill=\"{ThemeResource AccentFillColorDefaultBrush}\" />", StringComparison.Ordinal),
            "Slider thumb templates must fill from the Thumb background so state brushes stay fully opaque.");
        foreach (string target in new[]
                 {
                     "HorizontalTrackRect.Fill", "VerticalTrackRect.Fill",
                     "HorizontalDecreaseRect.Fill", "VerticalDecreaseRect.Fill",
                     "TopTickBar.Fill", "HorizontalInlineTickBar.Fill", "BottomTickBar.Fill",
                     "LeftTickBar.Fill", "VerticalInlineTickBar.Fill", "RightTickBar.Fill",
                 })
            Check(slider.Contains($"Target=\"{target}\"", StringComparison.Ordinal),
                $"The Slider disabled state must apply a solid brush to {target}.");
        Check(slider.Contains("Fill=\"{ThemeResource SliderThumbBackground}\"", StringComparison.Ordinal) &&
              !slider.Contains("SolidBackgroundFillColorBaseBrush\" />", StringComparison.Ordinal),
            "The Slider thumb center must use the opaque card-colored SliderThumbBackground brush.");
        Check(slider.Contains("<RowDefinition Height=\"*\" />", StringComparison.Ordinal) &&
              slider.Contains("<Grid x:Name=\"HorizontalTemplate\" Grid.Row=\"0\" Height=\"22\" VerticalAlignment=\"Center\">", StringComparison.Ordinal),
            "The 22 px slider track must be centered vertically inside the 24 px control instead of sitting 1 px high.");

        string app = Read("ClevoOpenControl.UI", "Themes", "AppResources.xaml");
        string appCheckBox = Block(app, "<Style x:Key=\"AppCheckBoxStyle\"");
        Check(appCheckBox.Contains("Property=\"MinWidth\" Value=\"0\"", StringComparison.Ordinal),
            "AppCheckBoxStyle must clear the default CheckBox MinWidth.");
    }

    private static void RoundedInputOutlinesUseSingleStroke()
    {
        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        string outline = Read("ClevoOpenControl.UI", "Controls", "OutlineBorder.cs");
        string outlineStyle = Block(shared, "<Style TargetType=\"controls:OutlineBorder\">");
        Check(outline.Contains("public sealed class OutlineBorder : ContentControl", StringComparison.Ordinal) &&
              outline.Contains("GetTemplateChild(OutlinePart) as Path", StringComparison.Ordinal) &&
              outline.Contains("RegisterPropertyChangedCallback(CornerRadiusProperty", StringComparison.Ordinal) &&
              outline.Contains("RegisterPropertyChangedCallback(BorderThicknessProperty", StringComparison.Ordinal) &&
              outline.Contains("new PathFigure", StringComparison.Ordinal) &&
              outline.Contains("new ArcSegment", StringComparison.Ordinal) &&
              outline.Contains("_outline.StrokeThickness = t;", StringComparison.Ordinal) &&
              outline.Contains("double inset = t / 2;", StringComparison.Ordinal) &&
              outline.Contains("_outline.Data = BuildRoundedGeometry(inset, inset, bodyWidth, bodyHeight,", StringComparison.Ordinal) &&
              outlineStyle.Contains("<Path x:Name=\"Outline\" IsHitTestVisible=\"False\" Stretch=\"None\"", StringComparison.Ordinal) &&
              outlineStyle.Contains("Fill=\"{TemplateBinding Background}\"", StringComparison.Ordinal) &&
              outlineStyle.Contains("Stroke=\"{TemplateBinding BorderBrush}\"", StringComparison.Ordinal) &&
              outlineStyle.Contains("<ContentPresenter x:Name=\"ContentHost\"", StringComparison.Ordinal),
            "OutlineBorder must be a templated ContentControl whose single Path is filled and stroked from the standard Background/BorderBrush properties, with the stroke centreline inset by half the thickness.");

        Check(!shared.Contains("AppControlInnerCornerRadius", StringComparison.Ordinal) &&
              !shared.Contains("AppOverlayInnerCornerRadius", StringComparison.Ordinal) &&
              !shared.Contains("x:Name=\"BackgroundBorder\"", StringComparison.Ordinal),
            "Rounded inputs must not go back to nested outer/inner rounded fills, which thicken at corners when layout snapping rounds the inset differently from the radius.");

        foreach (string style in new[] { "<Style x:Key=\"AppTextBoxStyle\"", "<Style x:Key=\"MultilineTextBoxStyle\"" })
        {
            string textBox = Block(shared, style);
            Check(textBox.Contains("<controls:OutlineBorder x:Name=\"Chrome\"", StringComparison.Ordinal) &&
                  textBox.Contains("Background=\"{TemplateBinding Background}\"", StringComparison.Ordinal) &&
                  textBox.Contains("BorderBrush=\"{TemplateBinding BorderBrush}\"", StringComparison.Ordinal) &&
                  textBox.Contains("BorderThickness=\"{TemplateBinding BorderThickness}\"", StringComparison.Ordinal) &&
                  textBox.Contains("CornerRadius=\"{TemplateBinding CornerRadius}\"", StringComparison.Ordinal) &&
                  textBox.Contains("Setter Target=\"Chrome.BorderBrush\" Value=\"{ThemeResource TextControlBorderBrushFocused}\"", StringComparison.Ordinal) &&
                  textBox.Contains("Setter Target=\"Chrome.Background\" Value=\"{ThemeResource ControlFillColorSecondaryBrush}\"", StringComparison.Ordinal) &&
                  !textBox.Contains("BorderElement", StringComparison.Ordinal) &&
                  !textBox.Contains("BackgroundElement", StringComparison.Ordinal),
                "TextBox outlines must be a single OutlineBorder with state setters on its BorderBrush and Background.");
        }

        string combo = Block(shared, "<Style TargetType=\"ComboBox\"");
        string popup = Block(combo, "<Popup x:Name=\"Popup\">", "</Popup>");
        string popupCompact = popup.Replace("\r", "").Replace("\n", "").Replace(" ", "");
        Check(combo.Contains("<controls:OutlineBorder x:Name=\"BackgroundRoot\"", StringComparison.Ordinal) &&
              combo.Contains("Background=\"{TemplateBinding Background}\"", StringComparison.Ordinal) &&
              combo.Contains("BorderBrush=\"{TemplateBinding BorderBrush}\"", StringComparison.Ordinal) &&
              combo.Contains("CornerRadius=\"{TemplateBinding CornerRadius}\"", StringComparison.Ordinal) &&
              CountIn(combo, "Storyboard.TargetName=\"BackgroundRoot\" Storyboard.TargetProperty=\"Background\"") == 3 &&
              CountIn(combo, "Storyboard.TargetName=\"BackgroundRoot\" Storyboard.TargetProperty=\"BorderBrush\"") == 3 &&
              popup.StartsWith("<Popup x:Name=\"Popup\">", StringComparison.Ordinal) &&
              CountIn(popup, "<Border") == 1 &&
              popup.Contains("<Border x:Name=\"PopupBorder\" Background=\"{ThemeResource ComboBoxDropDownBackground}\" BackgroundSizing=\"InnerBorderEdge\" BorderBrush=\"{ThemeResource ComboBoxDropDownBorderBrush}\" BorderThickness=\"{ThemeResource ComboBoxDropdownBorderThickness}\" Margin=\"0,-0.5,0,-1\" Padding=\"{ThemeResource ComboBoxDropdownBorderPadding}\" HorizontalAlignment=\"Stretch\" CornerRadius=\"{ThemeResource OverlayCornerRadius}\">", StringComparison.Ordinal) &&
              popupCompact.StartsWith("<Popupx:Name=\"Popup\"><Borderx:Name=\"PopupBorder\"", StringComparison.Ordinal) &&
              popupCompact.Contains("CornerRadius=\"{ThemeResourceOverlayCornerRadius}\"><ScrollViewerx:Name=\"ScrollViewer\"", StringComparison.Ordinal) &&
              !popup.Contains("<Grid", StringComparison.Ordinal) &&
              !popup.Contains("<controls:", StringComparison.Ordinal) &&
              !popup.Contains("<Border Padding=", StringComparison.Ordinal) &&
              popup.Contains("MinWidth=\"{Binding RelativeSource={RelativeSource TemplatedParent}, Path=TemplateSettings.DropDownContentMinWidth}\"", StringComparison.Ordinal) &&
              !combo.Contains("<controls:OutlineBorder x:Name=\"PopupBorder\"", StringComparison.Ordinal) &&
              !combo.Contains("x:Name=\"BackgroundBorder\"", StringComparison.Ordinal) &&
              !combo.Contains("Storyboard.TargetName=\"Background\"", StringComparison.Ordinal),
            "The ComboBox popup must keep WinUI's direct Popup > Border PopupBorder > ScrollViewer chain (any wrapper collapses TemplateSettings.DropDownContentMinWidth and the popup size). The closed ComboBox chrome stays a single-stroke OutlineBorder.");
    }

    private static void CoreServiceContracts()
    {
        string ipc = Read("ClevoOpenControl.Core", "Services", "CoreServiceClient.cs");
        string app = Read("ClevoOpenControl", "App.xaml.cs");
        string settings = Read("ClevoOpenControl.Core", "Services", "SettingsService.cs");
        string runtime = Read("ClevoOpenControl.UI", "Services", "AppRuntimeController.cs");
        string dchu = Read("ClevoOpenControl.Core", "Services", "Hardware", "Platforms", "Dchu", "Transport", "DchuProtocol.Native.cs");
        string pawn = Read("ClevoOpenControl.Core", "Services", "Hardware", "PawnIoDevice.cs");
        string coreProject = Read("ClevoOpenControl.Core", "ClevoOpenControl.Core.csproj");
        string installer = Read("installer", "fluentsetup.json");
        string service = Read("native", "crates", "coc-core-service", "src", "main.rs");
        string servicePawn = Read("native", "crates", "coc-core-service", "src", "pawnio.rs");
        string systemEvents = Read("ClevoOpenControl.Core", "Services", "SystemEventService.cs");
        Check(ipc.Contains("NamedPipeClientStream", StringComparison.Ordinal) &&
              ipc.Contains("ProcessIdToSessionId", StringComparison.Ordinal) &&
              ipc.Contains("CoreServiceExe = \"coc-core-service.exe\"", StringComparison.Ordinal) &&
              ipc.Contains("Path.Combine(AppContext.BaseDirectory, CoreServiceExe)", StringComparison.Ordinal) &&
              ipc.Contains("Process.Start", StringComparison.Ordinal) &&
              !ipc.Contains("CoreServiceDirectory", StringComparison.Ordinal) &&
              ipc.Contains("LoadOrCreateToken", StringComparison.Ordinal) &&
              ipc.Contains("RandomNumberGenerator.GetBytes(32)", StringComparison.Ordinal) &&
              ipc.Contains("--token-file", StringComparison.Ordinal) &&
              ipc.Contains("--client-path", StringComparison.Ordinal) &&
              ipc.Contains("CheckHealth()", StringComparison.Ordinal) &&
              ipc.Contains("WatchdogIntervalMs", StringComparison.Ordinal) &&
              ipc.Contains("TryLoadSettings", StringComparison.Ordinal) &&
              ipc.Contains("TrySaveSettings", StringComparison.Ordinal) &&
              ipc.Contains("TryEvaluateRuntime", StringComparison.Ordinal) &&
              ipc.Contains("DchuGetBuffer", StringComparison.Ordinal) &&
              ipc.Contains("TryPawnIoLoad", StringComparison.Ordinal) &&
              ipc.Contains("FnHotkeyReceived", StringComparison.Ordinal) &&
              ipc.Contains("StartHotkeySubscription", StringComparison.Ordinal) &&
              ipc.Contains("hotkeys.status", StringComparison.Ordinal) &&
              ipc.Contains("TryGetFanSample", StringComparison.Ordinal) &&
              ipc.Contains("\"fan.sample\"", StringComparison.Ordinal) &&
              ipc.Contains("TryGetCpuTemperature", StringComparison.Ordinal) &&
              ipc.Contains("\"cpu.temp\"", StringComparison.Ordinal) &&
              ipc.Contains("ProtocolVersion = 3", StringComparison.Ordinal) &&
              ipc.Contains("TryStartFanSchedule", StringComparison.Ordinal) &&
              ipc.Contains("TryGetTrayStatus", StringComparison.Ordinal) &&
              ipc.Contains("int PowerMode, bool Software, int ManualMask", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareService.Cooling.cs").Contains("AdoptCoreSchedule", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "FanController.cs").Contains("SyncRemoteHardwareState", StringComparison.Ordinal) &&
              ipc.Contains("EnsureEventStream", StringComparison.Ordinal) &&
              ipc.Contains("SystemEventReceived", StringComparison.Ordinal) &&
              ipc.Contains("events.subscribe", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareService.Cooling.cs").Contains("CoreServiceClient.TryGetFanSample(fresh, out var core)", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareService.Cooling.cs").Contains("CoreServiceClient.TryGetCpuTemperature((int)CpuIdentity.Vendor, CpuIdentity.Name", StringComparison.Ordinal) &&
              systemEvents.Contains("CoreServiceClient.SystemEventReceived", StringComparison.Ordinal) &&
              systemEvents.Contains("CoreServiceClient.EnsureEventStream", StringComparison.Ordinal) &&
              systemEvents.Contains("CoreServiceClient.IsActive && CoreServiceClient.EventStreamConnected", StringComparison.Ordinal) &&
              systemEvents.Contains("local && SuppressLocal", StringComparison.Ordinal),
            "The UI must connect to the core service over a per-session named pipe with a scoped token, reconnect watchdog and runtime transports, and consume core CPU temperature and system events.");
        Check(service.Contains("ConvertStringSecurityDescriptorToSecurityDescriptorW", StringComparison.Ordinal) &&
              service.Contains("PIPE_SDDL", StringComparison.Ordinal) &&
              service.Contains("PIPE_REJECT_REMOTE_CLIENTS", StringComparison.Ordinal) &&
              service.Contains("GetNamedPipeClientProcessId", StringComparison.Ordinal) &&
              service.Contains("QueryFullProcessImageNameW", StringComparison.Ordinal) &&
              service.Contains("GetNamedPipeClientSessionId", StringComparison.Ordinal) &&
              service.Contains("token_matches", StringComparison.Ordinal) &&
              service.Contains("CreateMutexW", StringComparison.Ordinal) &&
              service.Contains("HANDSHAKE_TIMEOUT_MS", StringComparison.Ordinal) &&
              service.Contains("PeekNamedPipe", StringComparison.Ordinal) &&
              service.Contains("MAX_ENCODED_DCHU_BYTES", StringComparison.Ordinal) &&
              service.Contains("events.subscribe", StringComparison.Ordinal) &&
              service.Contains("EventStream", StringComparison.Ordinal) &&
              service.Contains("\"fan.sample\"", StringComparison.Ordinal) &&
              service.Contains("\"cpu.temp\"", StringComparison.Ordinal) &&
              service.Contains("system_events::start", StringComparison.Ordinal) &&
              service.Contains("takes no arguments", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "protocol.rs").Contains("PROTOCOL_VERSION: u32 = 3", StringComparison.Ordinal) &&
              service.Contains("\"fan.schedule.start\"", StringComparison.Ordinal) &&
              service.Contains("\"fan.schedule.stop\"", StringComparison.Ordinal) &&
              service.Contains("\"fan.schedule.status\"", StringComparison.Ordinal) &&
              service.Contains("\"tray.status\"", StringComparison.Ordinal) &&
              FileExists("native", "crates", "coc-core-service", "src", "fan_scheduler.rs") &&
              FileExists("native", "crates", "coc-core-service", "src", "tray_status.rs") &&
              FileExists("native", "crates", "coc-core-service", "src", "gpu_power.rs") &&
              FileExists("native", "crates", "coc-core-service", "src", "nvml.rs") &&
              Read("native", "crates", "coc-core-service", "src", "fan_scheduler.rs").Contains("pub struct FanScheduler", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "fan_scheduler.rs").Contains("manual_duty_packet", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "fan_scheduler.rs").Contains("restore_fan_auto", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "tray_status.rs").Contains("pub fn sample(", StringComparison.Ordinal) &&
              FileExists("native", "crates", "coc-core-service", "src", "fan.rs") &&
              Read("native", "crates", "coc-core-service", "src", "fan.rs").Contains("decode_fan_status", StringComparison.Ordinal) &&
              FileExists("native", "crates", "coc-core-service", "src", "events.rs") &&
              Read("native", "crates", "coc-core-service", "src", "events.rs").Contains("pub struct EventHub", StringComparison.Ordinal) &&
              FileExists("native", "crates", "coc-core-service", "src", "cpu_temp.rs") &&
              Read("native", "crates", "coc-core-service", "src", "cpu_temp.rs").Contains("pub struct CpuTempSampler", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "cpu_temp.rs").Contains("intel_temperature", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "cpu_temp.rs").Contains("amd_temperature", StringComparison.Ordinal) &&
              FileExists("native", "crates", "coc-core-service", "src", "system_events.rs") &&
              Read("native", "crates", "coc-core-service", "src", "system_events.rs").Contains("WM_POWERBROADCAST", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "system_events.rs").Contains("state.events.publish", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "hotkey.rs").Contains("publish_hotkey", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "dchu.rs").Contains("call_gate", StringComparison.Ordinal) &&
              servicePawn.Contains("MODULES: [(&str, &[&str]); 6]", StringComparison.Ordinal) &&
              servicePawn.Contains("resolve_module", StringComparison.Ordinal) &&
              servicePawn.Contains("function not allowed for module", StringComparison.Ordinal) &&
              FileExists("native", "crates", "coc-core-service", "src", "hotkey.rs") &&
              Read("native", "crates", "coc-core-service", "src", "hotkey.rs").Contains("CM_Get_Device_Interface_ListW", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "hotkey.rs").Contains("OpenEventLogW", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "hotkey.rs").Contains("enable_key_events", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "FnHotkeyService.cs").Contains("CoreServiceClient.FnHotkeyReceived", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "FnHotkeyService.cs").Contains("CoreServiceClient.StartHotkeySubscription", StringComparison.Ordinal),
            "The core service must restrict pipe access and client identity, authenticate with a constant-time token, bound requests, host Fn hotkeys, CPU temperature and system events, and allow only bundled PawnIO modules/functions.");
        Check(app.Contains("CoreServiceClient.EnsureStarted(AppEnvironment.SettingsFile, AppEnvironment.LogDir)", StringComparison.Ordinal) &&
              CountIn(app, "CoreServiceClient.Shutdown(") >= 2 &&
              app.Contains("CoreServiceClient.Shutdown(releaseFan: !keepFan)", StringComparison.Ordinal) &&
              settings.Contains("CoreServiceClient.TryLoadSettings", StringComparison.Ordinal) &&
              settings.Contains("CoreServiceClient.TrySaveSettings", StringComparison.Ordinal) &&
              runtime.Contains("CoreServiceClient.TryEvaluateRuntime", StringComparison.Ordinal) &&
              dchu.Contains("CoreServiceClient.IsActive", StringComparison.Ordinal) &&
              dchu.Contains("RemoteSetDataEx", StringComparison.Ordinal) &&
              pawn.Contains("CoreServiceClient.TryPawnIoLoad", StringComparison.Ordinal) &&
              pawn.Contains("CoreServiceClient.TryPawnIoExecute", StringComparison.Ordinal) &&
              pawn.Contains("CoreServiceClient.EverActive", StringComparison.Ordinal),
            "The app must start/stop the core service and route settings, runtime and DCHU/PawnIO transport through it with a local fallback.");
        Check(coreProject.Contains("coc-core-service.exe", StringComparison.Ordinal) &&
              coreProject.Contains("Link=\"coc-core-service.exe\"", StringComparison.Ordinal) &&
              !coreProject.Contains("core\\ClevoOpenControl.exe", StringComparison.Ordinal) &&
              installer.Contains("\"coc-core-service.exe\"", StringComparison.Ordinal) &&
              FileExists("native", "crates", "coc-core-service", "src", "main.rs") &&
              FileExists("native", "crates", "coc-core-service", "src", "dchu.rs") &&
              FileExists("native", "crates", "coc-core-service", "src", "pawnio.rs") &&
              FileExists("native", "crates", "coc-core-service", "src", "cpu_temp.rs") &&
              FileExists("native", "crates", "coc-core-service", "src", "system_events.rs") &&
              FileExists("native", "crates", "coc-core-service", "src", "events.rs") &&
              FileExists("native", "crates", "coc-core", "src", "runtime_policy.rs") &&
              Read("native", "crates", "coc-core-service", "src", "main.rs").Contains("PIPE_REJECT_REMOTE_CLIENTS", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "dchu.rs").Contains("LoadLibraryW", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "pawnio.rs").Contains("IOCTL_LOAD_BINARY", StringComparison.Ordinal),
            "The Rust COC Core Service must own DCHU/fan telemetry and PawnIO transport, ship with the payload and be closed by the installer.");
    }

    private static void ProcessGroupingContracts()
    {
        string app = Read("ClevoOpenControl", "App.xaml.cs");
        string anchor = Read("ClevoOpenControl.Core", "Services", "ProcessGroupAnchor.cs");
        string program = Read("ClevoOpenControl", "Program.cs");
        string mainWindow = Read("ClevoOpenControl", "MainWindow.xaml.cs");
        string fnActions = Read("ClevoOpenControl.Core", "Services", "FnHotkeyActionService.cs");
        Check(anchor.Contains("WsPopup | WsVisible", StringComparison.Ordinal) &&
              anchor.Contains("WsExToolWindow | WsExNoActivate", StringComparison.Ordinal) &&
              anchor.Contains("ShowWindow(_hwnd, SwShowNoActivate)", StringComparison.Ordinal) &&
              anchor.Contains("-30000, -30000, 0, 0", StringComparison.Ordinal) &&
              anchor.Contains("ClevoOpenControl.ProcessGroupAnchor", StringComparison.Ordinal),
            "The UI process must own a zero-size visible tool-window anchor so Task Manager keeps the core child grouped with the application when the main window is closed to the tray.");
        int anchorIndex = app.IndexOf("ProcessGroupAnchor.Ensure()", StringComparison.Ordinal);
        int coreIndex = app.IndexOf("CoreServiceClient.EnsureStarted(AppEnvironment.SettingsFile, AppEnvironment.LogDir)", StringComparison.Ordinal);
        Check(anchorIndex >= 0 && coreIndex > anchorIndex &&
              app.Contains("public void MinimizeMainWindowToTray(MainWindow window)", StringComparison.Ordinal) &&
              app.Contains("window.CloseToTray();", StringComparison.Ordinal) &&
              app.Contains("_runtime?.TrimBackgroundNow();", StringComparison.Ordinal) &&
              !app.Contains("HandOffToShell", StringComparison.Ordinal) &&
              !app.Contains("ShellProcess", StringComparison.Ordinal) &&
              !FileExists("ClevoOpenControl.Core", "Services", "ShellHost.cs") &&
              !FileExists("ClevoOpenControl.Core", "Services", "ShellProcess.cs") &&
              !program.Contains("ShellSwitch", StringComparison.Ordinal) &&
              !program.Contains("CoreServiceSwitch", StringComparison.Ordinal),
            "The UI process must launch the core service child after creating the grouping anchor, stay resident in the tray with the main window visual tree destroyed, and carry no separate background-shell process.");
        Check(mainWindow.Contains("if (FindNavItem(tag) is null) tag = \"dashboard\";", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "SystemEventService.cs").Contains("WsExToolWindow | WsExNoActivate", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "system_events.rs").Contains("WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE", StringComparison.Ordinal) &&
              fnActions.Contains("case 202: // Caps Lock on", StringComparison.Ordinal) &&
              fnActions.Contains("FnNotificationGlyph.CapsLock", StringComparison.Ordinal) &&
              fnActions.Contains("FnNotificationGlyph.ScrollLock", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Services", "OsdService.cs").Contains("hostScale = WindowHelper.GetScale(this);", StringComparison.Ordinal),
            "Internal event and anchor windows must stay out of task switchers, restored page tags must be validated, lock-key OSD must follow EC state events, and the first OSD render must use the host DPI scale.");
    }

    private static void SharedActionPolicyContracts()
    {
        string fanModes = Read("ClevoOpenControl.Core", "Services", "FanModeService.cs");
        string hotkeys = Read("ClevoOpenControl.Core", "Services", "FnHotkeyActionService.cs");
        string app = Read("ClevoOpenControl", "App.xaml.cs");
        string appServices = Read("ClevoOpenControl.UI", "AppServices.cs");
        string runtime = Read("ClevoOpenControl.Core", "Services", "RuntimePolicy.cs");
        string controller = Read("ClevoOpenControl.Core", "Services", "Hardware", "FanController.cs");
        Check(fanModes.Contains("public sealed class FanModeService", StringComparison.Ordinal) &&
              fanModes.Contains("public FanModeResult ChangeFanMode(", StringComparison.Ordinal) &&
              fanModes.Contains("public bool TrySyncFanController(", StringComparison.Ordinal) &&
              fanModes.Contains("public bool TryStartCooling(bool initializeFans, bool sameHardware, Func<Func<bool>, bool> confirmCooling,", StringComparison.Ordinal) &&
              fanModes.Contains("CanResumeFullDutyOverride", StringComparison.Ordinal) &&
              hotkeys.Contains("public sealed class FnHotkeyActionService", StringComparison.Ordinal) &&
              hotkeys.Contains("public async Task HandleAsync(FnHotkeyEventArgs e)", StringComparison.Ordinal) &&
              hotkeys.Contains("_fan.ChangeFanMode(power, target)", StringComparison.Ordinal),
            "Fan-mode and Fn hotkey action policy must live in reusable Core services shared by UI and shell.");
        Check(appServices.Contains("public static FanModeService FanModes", StringComparison.Ordinal) &&
              appServices.Contains("FanModes.ChangeFanMode(", StringComparison.Ordinal) &&
              appServices.Contains("FanModes.TrySyncFanController(", StringComparison.Ordinal) &&
              app.Contains("new FnHotkeyActionService(", StringComparison.Ordinal) &&
              app.Contains("_ = _fnActions?.HandleAsync(e);", StringComparison.Ordinal) &&
              !app.Contains("private async Task HandleFnHotkeyAsync(", StringComparison.Ordinal) &&
              appServices.Contains("FanModes.TrySyncFanController(", StringComparison.Ordinal),
            "The UI must use the shared action services instead of keeping a duplicate hotkey/fan-mode implementation.");
        Check(runtime.Contains("efficiencyEnabled && !safeMode && !windowVisible && telemetryIdle;", StringComparison.Ordinal) ||
              runtime.Contains("efficiencyEnabled && !safeMode && !windowVisible && telemetryIdle", StringComparison.Ordinal),
            "Runtime policy must allow working-set trimming while software fan control is active.");
        Check(controller.Contains("TryActivateRemote", StringComparison.Ordinal) &&
              controller.Contains("CoreServiceClient.TryStartFanSchedule", StringComparison.Ordinal) &&
              controller.Contains("Core fan schedule stop unavailable: core service disconnected", StringComparison.Ordinal) &&
              controller.Contains("MaxFeedbackMisses", StringComparison.Ordinal) &&
              controller.Contains("ReassertIntervalMs", StringComparison.Ordinal) &&
              fanModes.Contains("A schedule already adopted from the core service is active", StringComparison.Ordinal),
            "The UI fan scheduler must route custom schedules through the core service with a disconnected-core fail-closed stop, and re-assert dropped or steady software duty.");
        Check(app.Contains("DisposeHardwareAfterTelemetry(restoreFanAuto: !keepFan, telemetryStopped)", StringComparison.Ordinal) &&
              app.Contains("CoreServiceClient.Shutdown(releaseFan: !keepFan)", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "MainWindow.xaml.cs").Contains("CloseToTray()", StringComparison.Ordinal) &&
              Read("native", "crates", "coc-core-service", "src", "main.rs")
                  .Contains("fan.schedule.status takes no arguments", StringComparison.Ordinal),
            "Hardening must keep the resident UI/core lifetime and fan release semantics, destroy the hidden window visual tree, and reject malformed core requests.");
    }

    private static void SwatchTemplatePreservesBackground()
    {
        string app = Read("ClevoOpenControl.UI", "Themes", "AppResources.xaml");
        string swatch = Block(app, "<Style x:Key=\"SwatchButtonStyle\"");
        Check(swatch.Contains("Background=\"{TemplateBinding Background}\"", StringComparison.Ordinal),
            "SwatchButtonStyle must render the template Background so preset colors are visible.");
        string picker = Read("ClevoOpenControl.UI", "Controls", "InlineColorPicker.xaml.cs");
        Check(picker.Contains("ThemeResources.Style(\"SwatchButtonStyle\")", StringComparison.Ordinal),
            "InlineColorPicker presets must use SwatchButtonStyle.");
    }

    private static void CardHeaderSpacingIsConsistent()
    {
        string[] pages =
        {
            Path.Combine("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml"),
            Path.Combine("ClevoOpenControl.Views", "Pages", "CoolingPage.xaml"),
            Path.Combine("ClevoOpenControl.Views", "Pages", "PowerPage.xaml"),
            Path.Combine("ClevoOpenControl.Views", "Pages", "LightingPage.xaml"),
            Path.Combine("ClevoOpenControl.Views", "Pages", "TemperaturePage.xaml"),
            Path.Combine("ClevoOpenControl.Views", "Pages", "BatteryPage.xaml"),
            Path.Combine("ClevoOpenControl.Views", "Pages", "MiscPage.xaml"),
            Path.Combine("ClevoOpenControl.Views", "Pages", "SettingsPage.xaml"),
            Path.Combine("ClevoOpenControl.Views", "Pages", "AboutPage.xaml"),
            Path.Combine("ClevoOpenControl.Views", "Windows", "FirstRunNoticeWindow.xaml"),
        };
        foreach (string relative in pages)
        {
            string text = Read(relative);
            Check(!text.Contains("Margin=\"0,0,0,2\"", StringComparison.Ordinal),
                $"{relative} still has a 2 px card header margin.");
        }
        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        string section = Block(shared, "<Style x:Key=\"SectionTitleStyle\"");
        string subsection = Block(shared, "<Style x:Key=\"SubSectionTitleStyle\"");
        Check(section.Contains("Property=\"Margin\" Value=\"0,0,0,8\"", StringComparison.Ordinal),
            "SectionTitleStyle must keep the standard 8 px bottom margin.");
        Check(subsection.Contains("Property=\"Margin\" Value=\"0,0,0,6\"", StringComparison.Ordinal),
            "SubSectionTitleStyle must keep the standard 6 px bottom margin.");
    }

    private static void DashboardMeasuresResponsiveLayout()
    {
        string code = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs");
        int start = code.IndexOf("public double MeasureNaturalHeight", StringComparison.Ordinal);
        Check(start >= 0, "DashboardPage.MeasureNaturalHeight is missing.");
        int layout = code.IndexOf("UpdateDashboardLayout(pageWidth, force: true)", start, StringComparison.Ordinal);
        int measure = code.IndexOf("content.Measure(", start, StringComparison.Ordinal);
        Check(layout > start && measure > layout &&
              code.Contains("BalanceCardRow(TelemetryPanel, contentWidth)", StringComparison.Ordinal) &&
              code.Contains("double? availableWidth = null", StringComparison.Ordinal),
            "MeasureNaturalHeight must balance the telemetry rows from the target width before measuring content.");
        string xaml = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml");
        Check(xaml.Contains("x:Name=\"WinPowerDcCombo\" Grid.Column=\"2\" Grid.Row=\"1\"", StringComparison.Ordinal) &&
              xaml.Contains("TextTrimming=\"CharacterEllipsis\"", StringComparison.Ordinal) &&
              xaml.Contains("x:Name=\"GpuNameText\" Style=\"{StaticResource CaptionTextStyle}\" TextWrapping=\"NoWrap\" TextTrimming=\"CharacterEllipsis\" MaxLines=\"1\"", StringComparison.Ordinal) &&
              xaml.Contains("Grid.Row=\"2\" x:Name=\"GpuClockLabel\"", StringComparison.Ordinal) &&
              xaml.Contains("Grid.Row=\"3\" x:Name=\"GpuVramLabel\"", StringComparison.Ordinal) &&
              xaml.Contains("ToolTipService.ToolTip=\"{x:Bind Display}\"", StringComparison.Ordinal) &&
              code.Contains("Grid.SetColumnSpan(WinPowerAcCombo, cap.HasBattery ? 1 : 3)", StringComparison.Ordinal) &&
              code.Contains("_gpuActivityDotBrush = dotBrush", StringComparison.Ordinal) &&
              code.Contains("ThemeResources.Brush(GpuActivityDot, _gpuActivityDotBrush,", StringComparison.Ordinal) &&
              xaml.Contains("x:Name=\"MemorySpecValue\" Style=\"{StaticResource MetricValueStyle}\" FontWeight=\"Normal\" TextAlignment=\"Right\" TextWrapping=\"WrapWholeWords\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "Assets", "Lang", "en.json").Contains("\"Overview.ShortCapacity\": \"Size\"", StringComparison.Ordinal),
            "Dashboard AC/DC power selectors must stay side by side, truncate long labels with tooltips, the GPU activity dot must follow theme switches, and English memory specs must fit without splitting MT/s.");
    }

    private static void BorderlessWindowsSuppressDwmFrame()
    {
        string helper = Read("ClevoOpenControl.UI", "Controls", "WindowHelper.cs");
        string nativeValues = Read("ClevoOpenControl.Core", "Services", "WindowsInteropValues.cs");
        Check(nativeValues.Contains("DwmNcRenderingEnabled = 2", StringComparison.Ordinal) &&
              helper.Contains("DwmNcRenderingEnabled = WindowsNative.DwmNcRenderingEnabled", StringComparison.Ordinal),
            "Borderless windows must keep non-client rendering enabled and set the border color to none.");
        Check(helper.Contains("TryDwmSet(hwnd, DwmwaBorderColor, DwmColorNone)", StringComparison.Ordinal),
            "Borderless windows must set DWMWA_BORDER_COLOR to none.");
        Check(helper.Contains("darkBorder ? 0x003A3A3A : 0x00E5E5E5", StringComparison.Ordinal),
            "Bordered windows must use the active theme's DWM border color instead of the stale black frame.");
        Check(helper.Contains("if (!customTitleBar) presenter.SetBorderAndTitleBar(border, false);", StringComparison.Ordinal) &&
              helper.Contains("window.SetTitleBar(titleBar);", StringComparison.Ordinal) &&
              helper.Contains("AttachTitleBarInsetFix(window, titleBar!)", StringComparison.Ordinal) &&
              helper.Contains("double dip = Math.Max(0, rightInset / scale);", StringComparison.Ordinal),
            "Custom-titlebar windows must keep the presenter title bar and scale the caption-button inset to DIPs.");
        Check(helper.Contains("ApplyBorderlessChrome", StringComparison.Ordinal) &&
              helper.Contains("BorderlessHwnds.Contains(hwnd)", StringComparison.Ordinal),
            "Borderless chrome must be re-applied when a hidden window is shown again.");
        string osd = Read("ClevoOpenControl.UI", "Services", "OsdService.cs");
        Check(osd.Contains("WindowHelper.ApplyBorderlessChrome(this)", StringComparison.Ordinal),
            "The OSD must re-apply borderless chrome after AppWindow.Show.");
        int clearHover = helper.IndexOf("ClearStaleCaptionHover(hwnd)", StringComparison.Ordinal);
        int showWindow = helper.IndexOf("window.AppWindow.Show();", StringComparison.Ordinal);
        Check(helper.Contains("WmNcMouseMove = 0x00A0", StringComparison.Ordinal) &&
              helper.Contains("new IntPtr(HtNowhere)", StringComparison.Ordinal) &&
              clearHover >= 0 && showWindow > clearHover &&
              helper.Contains("public static void ClearCaptionHover(Window window)", StringComparison.Ordinal) &&
              helper.Contains("OnCustomTitleBarActivated", StringComparison.Ordinal) &&
              helper.Contains("SizeRestored or SizeMaximized", StringComparison.Ordinal) &&
              helper.Contains("MinimizedHwnds.Remove(hWnd)", StringComparison.Ordinal) &&
              helper.Contains("if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) ClearStaleCaptionHover(hwnd);", StringComparison.Ordinal) &&
              helper.Contains("WmActivate = 0x0006", StringComparison.Ordinal) &&
              helper.Contains("WaInactive = 0", StringComparison.Ordinal) &&
              helper.Contains("((int)wParam & 0xFFFF) == WaInactive", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "MainWindow.xaml.cs").Contains("WindowHelper.ClearCaptionHover(this)", StringComparison.Ordinal),
            "Custom-titlebar windows must clear WinUI's stale caption hover before Show, after restore, on activation and on deactivation/minimize.");
    }

    private static void SettingsDropdownsPersistOffUiThread()
    {
        string settings = Read("ClevoOpenControl.Views", "Pages", "SettingsPage.xaml.cs");
        Check(settings.Contains("private async Task<bool> SavePreferenceAsync", StringComparison.Ordinal) &&
              settings.Contains("Task.Run(() => AppServices.Settings.Update(edit))", StringComparison.Ordinal),
            "Settings dropdown saves must run off the UI thread.");
        foreach (string edit in new[]
                 {
                     "s.Language = option.Code",
                     "s.Theme = option.Theme",
                     "s.OsdDurationMs = value",
                     "s.StartMinimized = option.MinimizeToTray",
                     "s.TelemetryIntervalMs = option.Milliseconds",
                     "s.LogRetentionDays = option.Days",
                     "s.UpdateCheckIntervalHours = option.Hours",
                 })
            Check(settings.Contains($"await SavePreferenceAsync({edit})", StringComparison.Ordinal) ||
                  settings.Contains($"await SavePreferenceAsync(s => {edit})", StringComparison.Ordinal),
                $"Dropdown edit was not moved to SavePreferenceAsync: {edit}");
        Check(settings.Contains("private async void LanguageCombo_SelectionChanged", StringComparison.Ordinal) &&
              settings.Contains("DispatcherQueue.TryEnqueue(() => AppServices.Loc.ApplyPreference(option.Code))", StringComparison.Ordinal),
            "Language changes must wait for the dropdown to close before refreshing pages.");
        Check(!settings.Contains("AppEnvironment.ApplyLogRetention();", StringComparison.Ordinal),
            "Log retention cleanup must not run synchronously on the UI thread.");
    }

    private static void HiddenPagesRefreshLanguageOnNavigate()
    {
        string main = Read("ClevoOpenControl", "MainWindow.xaml.cs");
        Check(main.Contains("_pendingLanguagePages", StringComparison.Ordinal) &&
              main.Contains("ApplyPageLanguage(visiblePage)", StringComparison.Ordinal) &&
              main.Contains("_pendingLanguagePages.Remove(page)", StringComparison.Ordinal),
            "Language changes must refresh the visible page immediately and defer hidden pages until navigation.");
        Check(!main.Contains("_dashboardPage?.ApplyLanguage();", StringComparison.Ordinal) &&
              !main.Contains("_coolingPage?.ApplyLanguage();", StringComparison.Ordinal),
            "MainWindow must not synchronously apply language to every cached page.");
    }

    private static void LightingSlidersRestoreTicks()
    {
        string lighting = Read("ClevoOpenControl.Views", "Pages", "LightingPage.xaml");
        foreach (string name in new[] { "BrightnessSlider", "SpeedSlider", "LightBarBrightnessSlider", "LightBarSpeedSlider" })
        {
            int index = lighting.IndexOf($"x:Name=\"{name}\"", StringComparison.Ordinal);
            Check(index >= 0, $"Missing lighting slider {name}.");
            int end = lighting.IndexOf("/>", index, StringComparison.Ordinal);
            string tag = lighting[index..end];
            Check(tag.Contains("TickPlacement=\"BottomRight\"", StringComparison.Ordinal) &&
                  tag.Contains("TickFrequency=\"1\"", StringComparison.Ordinal),
                $"Lighting slider {name} must show its tick marks.");
        }
    }

    private static void ChargeModeCardsHaveSpacing()
    {
        string battery = Read("ClevoOpenControl.Views", "Pages", "BatteryPage.xaml");
        Check(battery.Contains("x:Name=\"RbMaximum\"") &&
              battery.Contains("Margin=\"0,0,4,0\"") &&
              battery.Contains("Margin=\"4,0\"") &&
              battery.Contains("Margin=\"4,0,0,0\""),
            "Battery charge mode cards must keep a gap between adjacent cards.");
    }

    private static void LightingPreviewsCoalesceRendering()
    {
        string keyboard = Read("ClevoOpenControl.UI", "Controls", "KeyboardLightingPreview.cs");
        string lightBar = Read("ClevoOpenControl.UI", "Controls", "LightBarPreview.cs");
        string driver = Read("ClevoOpenControl.UI", "Controls", "PreviewAnimation.cs");
        foreach (string text in new[] { keyboard, lightBar })
        {
            Check(text.Contains("PreviewAnimation.ForLighting(this, () => IsAnimated, () => _speed, Render)", StringComparison.Ordinal) &&
                  !text.Contains("AppServices.Hardware.IsLightingAsleep", StringComparison.Ordinal) &&
                  text.Contains("new SolidColorBrush()", StringComparison.Ordinal) &&
                  !text.Contains("UiRenderCache", StringComparison.Ordinal),
                "Lighting previews must use the shared animation clock factory and preallocated brushes.");
        }
        Check(driver.Contains("Motion.Enabled", StringComparison.Ordinal) &&
              driver.Contains("IsEffectivelyVisible", StringComparison.Ordinal) &&
              driver.Contains("IsWindowActive", StringComparison.Ordinal) &&
              driver.Contains("WindowHelper.IsMinimized", StringComparison.Ordinal) &&
              driver.Contains("private void OnFrameTick", StringComparison.Ordinal) &&
              driver.Contains("_phase += dt * _rate()", StringComparison.Ordinal) &&
              driver.Contains("owner.Unloaded += OnUnloaded", StringComparison.Ordinal) &&
              driver.Contains("TelemetryCadence.PreviewFrameMs", StringComparison.Ordinal) &&
              driver.Contains("TelemetryCadence.PreviewIdlePollMs", StringComparison.Ordinal) &&
              driver.Contains("MotionTokens.PreviewStateCheckFrames", StringComparison.Ordinal) &&
              driver.Contains("static PreviewAnimation ForLighting(", StringComparison.Ordinal) &&
              driver.Contains("AppServices.Hardware.IsLightingAsleep", StringComparison.Ordinal),
            "Preview animation must respect reduced motion, visibility, window activation and unload.");
        Check(keyboard.Contains("private bool IsAnimated =>", StringComparison.Ordinal) &&
              keyboard.Contains("_previewEffect is not (KeyboardEffect.Custom or KeyboardEffect.Fn)", StringComparison.Ordinal) &&
              lightBar.Contains("private bool IsAnimated =>", StringComparison.Ordinal) &&
              lightBar.Contains("_previewEffect != LightBarEffect.Static", StringComparison.Ordinal) &&
              keyboard.Contains("(_speed - 1) * 0.4", StringComparison.Ordinal) &&
              lightBar.Contains("(_speed - 1) * 0.35", StringComparison.Ordinal),
            "Dynamic effects must animate while static effects and reduced motion show a deterministic snapshot.");
        Check(keyboard.Contains("private sealed class KeyVisual", StringComparison.Ordinal) &&
              !keyboard.Contains("Bevel", StringComparison.Ordinal) &&
              !keyboard.Contains("Gloss", StringComparison.Ordinal) &&
              !keyboard.Contains("Glow", StringComparison.Ordinal) &&
              keyboard.Contains("_keyCanvas.Children.Add(face)", StringComparison.Ordinal) &&
              lightBar.Contains("_canvas.Children.Add(_track)", StringComparison.Ordinal) &&
              !lightBar.Contains("Housing", StringComparison.Ordinal) &&
              !lightBar.Contains("Glow", StringComparison.Ordinal) &&
              !lightBar.Contains("Highlight", StringComparison.Ordinal) &&
              !lightBar.Contains("LinearGradientBrush", StringComparison.Ordinal),
            "Keyboard and light-bar previews must stay flat: one rounded shape per lamp, no bevel, gloss, glow, highlight or housing.");
        Check(keyboard.Contains("PerKeyColorsEqual", StringComparison.Ordinal) &&
              keyboard.Contains("_visuals.Length != keys.Length", StringComparison.Ordinal) &&
              lightBar.Contains("Math.Abs(w - _layoutWidth)", StringComparison.Ordinal) &&
              keyboard.Contains("visual.LastFill", StringComparison.Ordinal) &&
              lightBar.Contains("_lastFill", StringComparison.Ordinal) &&
              keyboard.Contains("TryCopyPerKeyBlinkFrame(_blinkBuffer", StringComparison.Ordinal) &&
              !keyboard.Contains("TryGetPerKeyBlinkFrame", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "PerKeyEffectEngine.cs")
                  .Contains("TryCopyBlinkFrame", StringComparison.Ordinal),
            "Lighting previews must reuse key and segment shapes, avoid per-frame blink allocations and skip unchanged brush assignments.");
    }

    private static void LightingPreviewGeometryAndLightThemeFollowFluent()
    {
        string keyboard = Read("ClevoOpenControl.UI", "Controls", "KeyboardLightingPreview.cs");
        string lightBar = Read("ClevoOpenControl.UI", "Controls", "LightBarPreview.cs");
        Check(keyboard.Contains("private readonly Border _deck", StringComparison.Ordinal) &&
              keyboard.Contains("_deck.CornerRadius = new CornerRadius(corner);", StringComparison.Ordinal) &&
              keyboard.Contains("double corner = Math.Min(8, h * 0.4);", StringComparison.Ordinal) &&
              !keyboard.Contains("_deck.RadiusX", StringComparison.Ordinal) &&
              lightBar.Contains("private static (double InsetX, double InsetY, double Gap) FrameMetrics(double width)", StringComparison.Ordinal) &&
              lightBar.Contains("return (padX + 4.433 * scale, padY + 3.334 * scale, Math.Max(2, w * 0.0095));", StringComparison.Ordinal) &&
              lightBar.Contains("double trackRadius = Math.Min(8, h * 0.4);", StringComparison.Ordinal) &&
              lightBar.Contains("Place(_track, new Rect(0, 0, Math.Max(0, w), Math.Max(0, h)), trackRadius, trackRadius);", StringComparison.Ordinal) &&
              lightBar.Contains("double segmentRadius = Math.Min(4, segmentHeight * 0.24);", StringComparison.Ordinal) &&
              lightBar.Contains("Color.FromArgb(255, 233, 237, 243)", StringComparison.Ordinal) &&
              !lightBar.Contains("13 * scale", StringComparison.Ordinal),
            "The light-bar preview must use the keyboard preview frame metrics, deck radius and colors.");
        string lightingXaml = Read("ClevoOpenControl.Views", "Pages", "LightingPage.xaml");
        string lightingCode = Read("ClevoOpenControl.Views", "Pages", "LightingPage.xaml.cs");
        Check(lightBar.Contains("public static double NaturalHeight(double width)", StringComparison.Ordinal) &&
              !lightBar.Contains("Height = 58;", StringComparison.Ordinal) &&
              lightingCode.Contains("SetPreviewHeight(LightBarPreviewHost, double.NaN);", StringComparison.Ordinal) &&
              !lightingCode.Contains("SetPreviewHeight(LightBarPreviewHost, height);", StringComparison.Ordinal) &&
              !lightingXaml.Contains("MinHeight=\"62\"", StringComparison.Ordinal),
            "The light-bar preview must use a compact natural height instead of inheriting the keyboard preview frame.");

        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        string light = Block(shared, "<ResourceDictionary x:Key=\"Light\">", "</ResourceDictionary>");
        Check(light.Contains("<SolidColorBrush x:Key=\"ApplicationBackgroundBrush\" Color=\"#FFF6F6F6\" />", StringComparison.Ordinal) &&
              light.Contains("<SolidColorBrush x:Key=\"TextFillColorPrimaryBrush\" Color=\"#FF2C2C2C\" />", StringComparison.Ordinal) &&
              light.Contains("<SolidColorBrush x:Key=\"TextFillColorSecondaryBrush\" Color=\"#FF727272\" />", StringComparison.Ordinal) &&
              light.Contains("<SolidColorBrush x:Key=\"ControlStrokeColorDefaultBrush\" Color=\"#FFEAEAEA\" />", StringComparison.Ordinal) &&
              light.Contains("<SolidColorBrush x:Key=\"TextControlBorderBrush\" Color=\"#FFE3E3E3\" />", StringComparison.Ordinal) &&
              !light.Contains("Color=\"#FFD5D5D5\"", StringComparison.Ordinal),
            "Light theme text and borders must use the softer Fluent/Microsoft Store palette.");
        string themes = Read("ClevoOpenControl.UI", "Controls", "ThemeResources.cs");
        Check(themes.Contains("Color.FromArgb(255, 0x2C, 0x2C, 0x2C)", StringComparison.Ordinal) &&
              themes.Contains("Color.FromArgb(255, 0x72, 0x72, 0x72)", StringComparison.Ordinal) &&
              themes.Contains("Color.FromArgb(255, 0xEA, 0xEA, 0xEA)", StringComparison.Ordinal) &&
              themes.Contains("Color.FromArgb(255, 0xFB, 0xFB, 0xFB)", StringComparison.Ordinal) &&
              themes.Contains("Color.FromArgb(255, 0xF6, 0xF6, 0xF6)", StringComparison.Ordinal),
            "Code-resolved light colors must match the XAML light palette.");
        Check(Read("ClevoOpenControl.UI", "Controls", "AppButton.cs")
                  .Contains("Color.FromArgb(255, 0x2C, 0x2C, 0x2C)", StringComparison.Ordinal),
            "AppButton must use the lighter Fluent light-theme text color.");

        string app = Read("ClevoOpenControl.UI", "Themes", "AppResources.xaml");
        string swatch = Block(app, "<Style x:Key=\"SwatchButtonStyle\"");
        Check(swatch.Contains("<VisualState x:Name=\"Disabled\">", StringComparison.Ordinal) &&
              swatch.Contains("<Setter Target=\"Swatch.Opacity\" Value=\"0.4\" />", StringComparison.Ordinal),
            "Disabled palette swatches must dim like other disabled controls.");
        string picker = Read("ClevoOpenControl.UI", "Controls", "InlineColorPicker.xaml.cs");
        string lighting = Read("ClevoOpenControl.Views", "Pages", "LightingPage.xaml.cs");
        Check(picker.Contains("IsEnabledChanged += (_, _) => UpdateDisabledVisual();", StringComparison.Ordinal) &&
              picker.Contains("public void SetEnabledVisual(bool enabled)", StringComparison.Ordinal) &&
              picker.Contains("bool enabled = IsEnabled && _visualEnabled;", StringComparison.Ordinal) &&
              picker.Contains("Spectrum.Opacity = opacity;", StringComparison.Ordinal) &&
              picker.Contains("HueBar.Opacity = opacity;", StringComparison.Ordinal) &&
              picker.Contains("PreviewSwatch.Opacity = opacity;", StringComparison.Ordinal) &&
              picker.Contains("Spectrum.IsHitTestVisible = enabled;", StringComparison.Ordinal) &&
              lighting.Contains("if (child is InlineColorPicker picker) picker.SetEnabledVisual(enabled);", StringComparison.Ordinal) &&
              lighting.Contains("SetPaletteEnabled(LightBarPalettePanel, colors.BarColor, dim: false);", StringComparison.Ordinal) &&
              lighting.Contains("LightBarColorPreview.Opacity = colors.BarColor ? 1 : 0.4;", StringComparison.Ordinal),
            "Disabled color pickers must be explicitly dimmed by the palette traversal and stay non-interactive.");

        foreach (string language in new[] { "zh-Hans", "zh-Hant" })
        {
            string json = Read("ClevoOpenControl", "Assets", "Lang", language + ".json");
            string on = language == "zh-Hans" ? "开启" : "開啟";
            string off = language == "zh-Hans" ? "关闭" : "關閉";
            Check(json.Contains($"\"Controls.StateOn\": \"{on}\"") &&
                  json.Contains($"\"Controls.StateOff\": \"{off}\"") &&
                  json.Contains($"\"Controls.Gpu.StatusDisabled\": \"{off}\"") &&
                  json.Contains($"\"Osd.TouchpadOn\": \"{on}\"") &&
                  json.Contains($"\"Osd.TouchpadOff\": \"{off}\"") &&
                  json.Contains($"\"Osd.CameraOn\": \"{on}\"") &&
                  json.Contains($"\"Osd.CameraOff\": \"{off}\""),
                $"{language} on/off status labels must use the shortened wording.");
        }
    }

    private static void NavigationAndGpuManagementFollowFluent()
    {
        string app = Read("ClevoOpenControl.UI", "Themes", "AppResources.xaml");
        string navLabel = Block(app, "<Style x:Key=\"NavLabelStyle\"", "</Style>");
        string mainXaml = Read("ClevoOpenControl", "MainWindow.xaml");
        string mainCode = Read("ClevoOpenControl", "MainWindow.xaml.cs");
        Check(navLabel.Contains("Value=\"{ThemeResource TextFillColorSecondaryBrush}\"", StringComparison.Ordinal) &&
              mainXaml.Contains("Kind=\"NavPower\" Foreground=\"{ThemeResource TextFillColorSecondaryBrush}\"", StringComparison.Ordinal) &&
              mainCode.Contains("UpdateNavItemForegrounds()", StringComparison.Ordinal) &&
              mainCode.Contains("AccentTextFillColorPrimaryBrush", StringComparison.Ordinal) &&
              mainCode.Contains("ThemeResources.SecondaryText(NavList)", StringComparison.Ordinal),
            "Navigation icons and labels must use the secondary light-theme color when unselected and the accent color when selected.");

        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        string buttonIcon = Block(shared, "<Style x:Key=\"ButtonIconStyle\"", "</Style>");
        string appButton = Read("ClevoOpenControl.UI", "Controls", "AppButton.cs");
        Check(buttonIcon.Contains("TextFillColorSecondaryBrush", StringComparison.Ordinal) &&
              appButton.Contains("Color.FromArgb(255, 0xFD, 0xFD, 0xFD)", StringComparison.Ordinal) &&
              appButton.Contains("Color.FromArgb(255, 0xE5, 0xE5, 0xE5)", StringComparison.Ordinal) &&
              shared.Contains("<SolidColorBrush x:Key=\"ButtonBorderBrush\" Color=\"#FFE5E5E5\" />", StringComparison.Ordinal),
            "Icon buttons must use the softer Fluent light fill/border and a secondary icon color.");

        string dashboardXaml = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml");
        string dashboard = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs");
        Check(dashboardXaml.Contains("x:Name=\"GpuModeRow\"", StringComparison.Ordinal) &&
              dashboard.Contains("private static bool SupportsGpuSwitch(GpuSwitchInfo? info)", StringComparison.Ordinal) &&
              dashboard.Contains("bool hasActivity = cap.HasIntegratedGpu || cap.HasDiscreteGpu || AppServices.Hardware.DiscreteGpu.HasGpuActivity;", StringComparison.Ordinal) &&
              dashboard.Contains("GpuModeRow.Visibility = hasSwitch ? Visibility.Visible : Visibility.Collapsed;", StringComparison.Ordinal) &&
              dashboard.Contains("GpuSwitchTitle.Text = AppServices.Loc[hasSwitch ? \"Controls.GpuSwitch\" : \"Gpu.Manage.Title\"];", StringComparison.Ordinal) &&
              dashboard.Contains("GpuActivityTitle.Text = loc[\"Gpu.Activity.ManageTitle\"];", StringComparison.Ordinal) &&
              dashboard.Contains("string adapterLabel = string.IsNullOrWhiteSpace(activity.Name)", StringComparison.Ordinal) &&
              dashboard.Contains("GpuActivityStatus.Text = string.IsNullOrEmpty(adapterLabel) ? status : $\"{adapterLabel} · {status}\";", StringComparison.Ordinal),
            "GPU activity must be adapter-neutral app management, keep the adapter in its status line and stay available for integrated, discrete and hybrid graphics.");
        foreach (string language in new[] { "en", "zh-Hans", "zh-Hant" })
        {
            string json = Read("ClevoOpenControl", "Assets", "Lang", language + ".json");
            Check(json.Contains("\"Gpu.Activity.ManageTitle\"", StringComparison.Ordinal),
                $"{language} must provide the adapter-neutral GPU app-management label.");
        }
    }

    private static void MotionFollowsWinUiGuidelines()
    {
        string mainCode = Read("ClevoOpenControl", "MainWindow.xaml.cs");
        string transition = Read("ClevoOpenControl.UI", "Controls", "PageTransition.cs");
        string motion = Read("ClevoOpenControl.UI", "Controls", "Motion.cs");
        string tokens = Read("ClevoOpenControl.Core", "Models", "MotionTokens.cs");
        Check(mainCode.Contains("PageTransition _pageTransition = new()", StringComparison.Ordinal) &&
              mainCode.Contains("_pageTransition.Play(page, nextIndex < previousIndex ? -1 : 1)", StringComparison.Ordinal) &&
              mainCode.Contains("_pageTransition.Reset(page)", StringComparison.Ordinal) &&
              !mainCode.Contains("Storyboard", StringComparison.Ordinal) &&
              transition.Contains("if (!Motion.Enabled)", StringComparison.Ordinal) &&
              transition.Contains("double offset = direction * MotionTokens.PageTransitionOffsetDip;", StringComparison.Ordinal) &&
              transition.Contains("var duration = Motion.PageTransitionDuration;", StringComparison.Ordinal) &&
              transition.Contains("var ease = Motion.EaseOut();", StringComparison.Ordinal) &&
              transition.Contains("Storyboard.SetTargetProperty(fade, \"Opacity\")", StringComparison.Ordinal) &&
              transition.Contains("Storyboard.SetTargetProperty(slide, \"X\")", StringComparison.Ordinal) &&
              transition.Contains("Motion.Reset(page);", StringComparison.Ordinal) &&
              motion.Contains("ThemeResources.AnimationsEnabled", StringComparison.Ordinal) &&
              motion.Contains("MotionTokens.PageTransitionMs", StringComparison.Ordinal) &&
              motion.Contains("MotionTokens.OsdFadeMs", StringComparison.Ordinal) &&
              tokens.Contains("PageTransitionMs = 180", StringComparison.Ordinal) &&
              tokens.Contains("PageTransitionOffsetDip = 16", StringComparison.Ordinal) &&
              tokens.Contains("OsdFadeMs = 150", StringComparison.Ordinal) &&
              tokens.Contains("NavTransitionMs = 120", StringComparison.Ordinal) &&
              tokens.Contains("ToggleTransitionMs = 150", StringComparison.Ordinal),
            "Page navigation must use the shared PageTransition runner/Motion tokens and respect reduced-motion settings.");

        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        string toggle = Block(shared, "<Style TargetType=\"ToggleSwitch\">");
        string button = Block(shared, "<Style x:Key=\"AppButtonStyle\"");
        Check(toggle.Contains("<VisualStateGroup.Transitions>", StringComparison.Ordinal) &&
              toggle.Contains("<VisualTransition GeneratedDuration=\"0:0:0.15\" />", StringComparison.Ordinal) &&
              toggle.Contains("<TranslateTransform x:Name=\"KnobTransform\" X=\"0\" />", StringComparison.Ordinal) &&
              toggle.Contains("<Setter Target=\"KnobTransform.X\" Value=\"20\" />", StringComparison.Ordinal) &&
              button.Contains("<PointerDownThemeAnimation TargetName=\"Root\" />", StringComparison.Ordinal) &&
              button.Contains("<PointerUpThemeAnimation Storyboard.TargetName=\"Root\" />", StringComparison.Ordinal) &&
              button.Contains("RenderTransformOrigin=\"0.5,0.5\"", StringComparison.Ordinal),
            "Toggle switches must slide their thumb and buttons must use the WinUI press/release motion.");
        string app = Read("ClevoOpenControl.UI", "Themes", "AppResources.xaml");
        string nav = Block(app, "<Style x:Key=\"NavItemStyle\"");
        Check(nav.Contains("<VisualTransition GeneratedDuration=\"0:0:0.12\" />", StringComparison.Ordinal) &&
              toggle.Contains("GeneratedDuration=\"0:0:0.15\"", StringComparison.Ordinal) &&
              tokens.Contains("NavTransitionMs = 120", StringComparison.Ordinal) &&
              tokens.Contains("ToggleTransitionMs = 150", StringComparison.Ordinal),
            "Navigation and toggle template transitions must stay in sync with MotionTokens.");
    }

    private static void TelemetryDetailsAndDisplayInfoAreWired()
    {
        string dashboardXaml = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml");
        string dashboard = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs");
        Check(dashboardXaml.Contains("<Button x:Name=\"DisplayModelPill\"", StringComparison.Ordinal) &&
              dashboardXaml.Contains("Click=\"DisplayModelPill_Click\"", StringComparison.Ordinal) &&
              dashboard.Contains("DisplayInfoService.GetDisplayInfo", StringComparison.Ordinal) &&
              dashboard.Contains("dialog.LoadDetails(loc[\"DisplayInfo.Title\"], entries)", StringComparison.Ordinal) &&
              dashboard.Contains("DisplayDpmsText(info, loc)", StringComparison.Ordinal) &&
              dashboard.Contains("Add(\"DisplayInfo.Dpms\", DisplayDpmsText(info, loc));", StringComparison.Ordinal) &&
              dashboard.Contains("DisplaySizeText(info)", StringComparison.Ordinal) &&
              dashboard.Contains("DisplayInfo.Tooltip", StringComparison.Ordinal),
            "The internal display model pill must be clickable and open an EDID details dialog.");

        string systemInfo = Read("ClevoOpenControl.Views", "Windows", "SystemInfoWindow.xaml.cs");
        string osProvider = Read("ClevoOpenControl.Core", "Services", "Hardware", "OsHardwareProvider.cs");
        Check(systemInfo.Contains("Add(\"SysInfo.MeFirmware\", info.MeFirmware);", StringComparison.Ordinal) &&
              systemInfo.IndexOf("SysInfo.EcFirmware", StringComparison.Ordinal) <
              systemInfo.IndexOf("SysInfo.MeFirmware", StringComparison.Ordinal) &&
              systemInfo.Contains("public void LoadDetails(", StringComparison.Ordinal) &&
              osProvider.Contains("@\"root\\Intel_ME\"", StringComparison.Ordinal) &&
              osProvider.Contains("SELECT FWVersion FROM ME_System", StringComparison.Ordinal),
            "System information must show ME firmware below EC firmware and support reusable detail rows.");

        string tempXaml = Read("ClevoOpenControl.Views", "Pages", "TemperaturePage.xaml");
        string tempCode = Read("ClevoOpenControl.Views", "Pages", "TemperaturePage.xaml.cs");
        Check(tempXaml.Contains("x:Name=\"CpuMaxCoreTempLabel\"", StringComparison.Ordinal) &&
              tempXaml.Contains("Grid.Column=\"3\" Style=\"{StaticResource MetricLabelStyle}\"", StringComparison.Ordinal) &&
              tempXaml.Contains("Grid.Column=\"4\" Style=\"{StaticResource MetricValueStyle}\"", StringComparison.Ordinal) &&
              tempXaml.Contains("x:Name=\"GpuHotspotTempRow\"", StringComparison.Ordinal) &&
              tempCode.Contains("ConfigurePairColumns(CpuPackageGrid, Math.Max(2, _corePairs))", StringComparison.Ordinal) &&
              tempCode.Contains("MemoryModuleLabels.Friendly(module.Locator)", StringComparison.Ordinal) &&
              tempCode.Contains("FormatDiskTemp(disk, loc)", StringComparison.Ordinal) &&
              tempCode.Contains("GpuHotspotTempRow.Visibility = VisibleIf(gpuHotspot)", StringComparison.Ordinal) &&
              tempCode.Contains("GpuCoreTempRow.Visibility = VisibleIf(gpuCore)", StringComparison.Ordinal) &&
              !tempCode.Contains("GpuCoreTempRow.Visibility = VisibleIf(gpuTemp || paused)", StringComparison.Ordinal) &&
              tempCode.Contains("CpuMaxCoreTempValue.Text = FormatTemp(maxCore, loc);", StringComparison.Ordinal),
            "Temperature page must show readable CPU cores, GPU hotspot and dual disk temperatures while hiding unavailable GPU rows.");

        string powerXaml = Read("ClevoOpenControl.Views", "Pages", "PowerPage.xaml");
        string powerCode = Read("ClevoOpenControl.Views", "Pages", "PowerPage.xaml.cs");
        Check(powerXaml.Contains("x:Name=\"LivePowerGrid\"", StringComparison.Ordinal) &&
              !powerXaml.Contains("x:Name=\"PkgPowerRow\"", StringComparison.Ordinal) &&
              powerCode.Contains("LivePowerKeys", StringComparison.Ordinal) &&
              powerXaml.Contains("MaxColumns=\"4\"", StringComparison.Ordinal) &&
              powerCode.Contains("SetLivePowerTile(\"ia\", sample?.CpuIAPowerW)", StringComparison.Ordinal) &&
              powerCode.Contains("SetLivePowerTile(\"dram\", sample?.CpuDramPowerW)", StringComparison.Ordinal) &&
              powerCode.Contains("SetLivePowerTile(\"aux\", gpuAsleep ? null : sample?.GpuAuxPowerW)", StringComparison.Ordinal) &&
              powerCode.Contains("double? total = cpu.HasValue && gpu.HasValue ? cpu.Value + gpu.Value : null;", StringComparison.Ordinal),
            "Live power must render up to four tiles per row and include RAPL domains, GPU 12VHPWR and package+GPU total.");
        foreach (string language in new[] { "en", "zh-Hans", "zh-Hant" })
        {
            string json = Read("ClevoOpenControl", "Assets", "Lang", language + ".json");
            Check(json.Contains("\"Power.CpuIaPower\"", StringComparison.Ordinal) &&
                  json.Contains("\"Power.CpuGtPower\"", StringComparison.Ordinal) &&
                  json.Contains("\"Power.CpuDramPower\"", StringComparison.Ordinal) &&
                  json.Contains("\"Power.GpuAuxPower\"", StringComparison.Ordinal) &&
                  json.Contains("\"Temperature.MaxCore\"", StringComparison.Ordinal) &&
                  json.Contains("\"Temperature.GpuHotspot\"", StringComparison.Ordinal) &&
                  json.Contains("\"Temperature.DiskDualTempTip\"", StringComparison.Ordinal) &&
                  json.Contains("\"DisplayInfo.Title\"", StringComparison.Ordinal) &&
                  json.Contains("\"DisplayInfo.Dpms\"", StringComparison.Ordinal) &&
                  json.Contains("\"DisplayInfo.Dpms.Standby\"", StringComparison.Ordinal) &&
                  json.Contains("\"SysInfo.MeFirmware\"", StringComparison.Ordinal) &&
                  json.Contains("\"Lighting.Effect.FadeInOut\"", StringComparison.Ordinal) &&
                  !json.Contains("\"Power.TotalPower\": \"CPU + GPU\"", StringComparison.Ordinal),
                $"{language} must include the new display, telemetry and power labels.");
        }
        Check(Read("ClevoOpenControl", "Assets", "Lang", "zh-Hans.json").Contains("\"SysInfo.MeFirmware\": \"ME 固件\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "Assets", "Lang", "zh-Hant.json").Contains("\"SysInfo.MeFirmware\": \"ME 韌體\"", StringComparison.Ordinal),
            "The ME firmware label must match the concise EC firmware label.");

        string settingsXaml = Read("ClevoOpenControl.Views", "Pages", "SettingsPage.xaml");
        string settingsCode = Read("ClevoOpenControl.Views", "Pages", "SettingsPage.xaml.cs");
        string settingsModel = Read("ClevoOpenControl.Core", "Models", "AppSettings.cs");
        string appCode = Read("ClevoOpenControl", "App.xaml.cs");
        string telemetry = Read("ClevoOpenControl.Core", "Services", "Hardware", "TelemetryService.cs");
        string lhm = Read("ClevoOpenControl.Core", "Services", "Hardware", "LhmSensorService.cs");
        Check(!settingsXaml.Contains("GpuSensorEnhancement", StringComparison.Ordinal) &&
              !settingsCode.Contains("GpuSensorEnhancement", StringComparison.Ordinal) &&
              !settingsModel.Contains("GpuSensorEnhancement", StringComparison.Ordinal) &&
              !appCode.Contains("GpuSensorEnhancementEnabled", StringComparison.Ordinal) &&
              !telemetry.Contains("GpuSensorEnhancementEnabled", StringComparison.Ordinal) &&
              lhm.Contains("IsCpuEnabled = groups.HasFlag(LhmSensorGroups.Cpu)", StringComparison.Ordinal) &&
              lhm.Contains("IsMotherboardEnabled = groups.HasFlag(LhmSensorGroups.Motherboard)", StringComparison.Ordinal) &&
              lhm.Contains("IsMemoryEnabled = groups.HasFlag(LhmSensorGroups.Memory)", StringComparison.Ordinal) &&
              lhm.Contains("IsStorageEnabled = groups.HasFlag(LhmSensorGroups.Storage)", StringComparison.Ordinal) &&
              lhm.Contains("public LhmSnapshot? SampleSnapshot(bool includeGpu = true)", StringComparison.Ordinal) &&
              lhm.Contains("internal const int CacheLifetimeMs = TelemetryCadence.LhmSampleMs;", StringComparison.Ordinal) &&
              telemetry.Contains("ApplyLhmEnrichment(snap, caps, skipGpu: anyDiscreteSleeping)", StringComparison.Ordinal) &&
              telemetry.Contains("ConfirmTelemetryCapabilities(", StringComparison.Ordinal),
            "LibreHardwareMonitor must always enrich CPU/GPU/memory/motherboard/storage sensors without a settings switch.");
        foreach (string language in new[] { "en", "zh-Hans", "zh-Hant" })
        {
            string json = Read("ClevoOpenControl", "Assets", "Lang", language + ".json");
            Check(!json.Contains("\"Settings.GpuSensorEnhancement\"", StringComparison.Ordinal),
                $"{language} must not keep the removed GPU sensor enhancement labels.");
        }

        string windowHelper = Read("ClevoOpenControl.UI", "Controls", "WindowHelper.cs");
        Check(windowHelper.Contains("bool shown = IsShown(window);", StringComparison.Ordinal) &&
              windowHelper.Contains("double width = shown && root.ActualWidth > 1 ? root.ActualWidth", StringComparison.Ordinal) &&
              windowHelper.Contains("double clientWidth = clientPxWidth > 1 ? clientPxWidth / scale : 0;", StringComparison.Ordinal) &&
              windowHelper.Contains("int frameHeight = Math.Max(0, outerHeight - clientPxHeight);", StringComparison.Ordinal) &&
              windowHelper.Contains("ReconcileFit(window, root, minHeight, limit, fitScroll);", StringComparison.Ordinal) &&
              !windowHelper.Contains("FitHeightSlackDip", StringComparison.Ordinal),
            "Hidden dialogs must fit using their measured client width and frame pixels, then reconcile against realized layout without fixed slack.");
    }

    private static void AdditionalControlContracts()
    {
        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        Check(shared.Contains("AppTextCommandBarContextFlyout", StringComparison.Ordinal) &&
              shared.Contains("AppTextCommandBarSelectionFlyout", StringComparison.Ordinal) &&
              shared.Contains("AreOpenCloseAnimationsEnabled=\"False\"", StringComparison.Ordinal),
            "Custom TextBox templates must keep context/selection flyouts with open/close animations disabled.");
        Check(shared.Contains("Property=\"ManipulationMode\" Value=\"None\"", StringComparison.Ordinal),
            "The Slider style must disable touch manipulation so it does not steal page scrolling.");
        Check(shared.CountOccurrences("<SolidColorBrush x:Key=\"ComboBoxDropDownBackground\"") == 3 &&
              shared.CountOccurrences("<SolidColorBrush x:Key=\"ComboBoxDropDownBorderBrush\"") == 3 &&
              shared.CountOccurrences("<SolidColorBrush x:Key=\"ComboBoxBackgroundBorderBrushFocused\"") == 3,
            "ComboBox popup and focused-ring brushes must be overridden in all three theme dictionaries.");
        Check(shared.Contains("<Setter Property=\"UseSystemFocusVisuals\" Value=\"True\" />", StringComparison.Ordinal) &&
              shared.Contains("x:Key=\"ComboBoxBackgroundBorderBrushFocused\" Color=\"Transparent\"", StringComparison.Ordinal),
            "ComboBox focus must use the system focus visual instead of the white WinUI highlight ring.");
        string popupChrome = Read("ClevoOpenControl.UI", "Controls", "PopupChrome.cs");
        Check(popupChrome.Contains("DesktopPopupSiteBridge", StringComparison.Ordinal) &&
              popupChrome.Contains("DesktopChildSiteBridge", StringComparison.Ordinal) &&
              popupChrome.Contains("DwmwaBorderColor", StringComparison.Ordinal) &&
              popupChrome.Contains("DwmwaUseImmersiveDarkMode", StringComparison.Ordinal),
            "Windowed ComboBox popups must receive dark DWM chrome and no light border.");
        string appStartup = Read("ClevoOpenControl", "App.xaml.cs");
        Check(appStartup.Contains("PopupChrome.Install();", StringComparison.Ordinal),
            "Popup chrome hook must be installed at startup.");

        string app = Read("ClevoOpenControl.UI", "Themes", "AppResources.xaml");
        string nav = Block(app, "<Style x:Key=\"NavItemStyle\"");
        Check(nav.Contains("Property=\"MinHeight\" Value=\"52\"", StringComparison.Ordinal),
            "Navigation items must fit all nine entries at the minimum window height.");

        string grid = Read("ClevoOpenControl.UI", "Controls", "UniformGrid.cs");
        Check(grid.Contains("rowHeights.Max()) * rows", StringComparison.Ordinal),
            "UniformGrid must reserve the tallest row height for every row it arranges.");
        string hue = Read("ClevoOpenControl.UI", "Controls", "HueSlider.cs");
        Check(hue.Contains("(p.X - pad) / span", StringComparison.Ordinal),
            "Horizontal hue dragging must use the same inset as the drawn bar.");
        string keyboard = Read("ClevoOpenControl.UI", "Controls", "KeyboardLightingPreview.cs");
        Check(keyboard.Contains("private double CurrentTime => _animation.IsRunning ? _animation.Phase : (_speed - 1) * 0.4;", StringComparison.Ordinal) &&
              !keyboard.Contains("_phase +=", StringComparison.Ordinal),
            "Keyboard preview must use the shared animation clock with a deterministic reduced-motion snapshot.");

        string windowHelper = Read("ClevoOpenControl.UI", "Controls", "WindowHelper.cs");
        Check(windowHelper.Contains("private static void ApplyDwmChrome(IntPtr hwnd, bool border)") &&
              windowHelper.Contains("ApplyDwmChrome(hwnd, border);") &&
              CountIn(windowHelper, "DwmwaTransitionsForcedisabled") >= 2 &&
              Read("ClevoOpenControl.UI", "Controls", "PopupChrome.cs").Contains("DwmwaTransitionsForcedisabled", StringComparison.Ordinal) &&
              CountIn(windowHelper, "ApplyDwmChrome(hwnd, false);") >= 3 &&
              CountIn(windowHelper, "ApplyDwmChrome(hwnd, true);") >= 2 &&
              CountIn(windowHelper, "ApplyDwmChrome(hwnd, !borderless)") >= 1,
            "Every window and popup must re-assert DWM transitions disabled on configure and show.");

        string sharedThemes = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        string tooltipStyle = Block(sharedThemes, "<Style TargetType=\"ToolTip\"", "</Style>");
        Check(!tooltipStyle.Contains("<ControlTemplate", StringComparison.Ordinal) &&
              !tooltipStyle.Contains("VisualStateManager", StringComparison.Ordinal),
            "ToolTips must keep WinUI's default template so ToolTipService closes them normally.");
        string popupChromeCursor = Read("ClevoOpenControl.UI", "Controls", "PopupChrome.cs");
        Check(popupChromeCursor.Contains("SetClassLongPtrW(hwnd, GclpHcursor, arrow)", StringComparison.Ordinal) &&
              popupChromeCursor.Contains("SetCursor(arrow)", StringComparison.Ordinal) &&
              popupChromeCursor.Contains("LoadCursorW", StringComparison.Ordinal),
            "WinUI popup windows need the arrow class cursor to prevent the transient resize/loading cursor on ComboBox and flyouts.");
        string appButton = Read("ClevoOpenControl.UI", "Controls", "AppButton.cs");
        string themeResources = Read("ClevoOpenControl.UI", "Controls", "ThemeResources.cs");
        Check(appButton.Contains("ThemeService.ThemeApplied += OnThemeApplied;", StringComparison.Ordinal) &&
              appButton.Contains("ThemeService.ThemeApplied -= OnThemeApplied;", StringComparison.Ordinal) &&
              themeResources.Contains("ThemeService.Resolve(AppServices.Settings.Current.Theme)", StringComparison.Ordinal),
            "Code-coloured controls must repaint from the app theme after theme switches, including collapsed panels.");
        string nvml = Read("ClevoOpenControl.Core", "Services", "Hardware", "NvmlClient.cs");
        Check(nvml.Contains("nvmlDeviceSetPowerManagementLimit_v2", StringComparison.Ordinal) &&
              nvml.Contains("TrySetPowerLimit", StringComparison.Ordinal) &&
              nvml.Contains("TryProbePowerLimitSupport", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Models", "HardwareCapabilities.cs").Contains("SupportsSoftwareLimit", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "OsHardwareProvider.Gpu.cs").Contains("SupportsSoftwareLimit = _nvml.TryProbePowerLimitSupport()", StringComparison.Ordinal),
            "GPU power-limit support must be probed through NVML; devices without a software-writable limit interface must hide the card.");
        string sysInfo = Read("ClevoOpenControl.Views", "Windows", "SystemInfoWindow.xaml.cs");
        string sysInfoXaml = Read("ClevoOpenControl.Views", "Windows", "SystemInfoWindow.xaml");
        Check(sysInfo.Contains("ShowForOwnerAsync", StringComparison.Ordinal) &&
              sysInfo.Contains("WindowHelper.FitHeightToContent(this, RootGrid, maxHeight: 764, minHeight: 240);", StringComparison.Ordinal) &&
              !sysInfo.Contains("146 + rowCount * 26", StringComparison.Ordinal) &&
              !sysInfoXaml.Contains("<ScrollViewer", StringComparison.Ordinal) &&
              sysInfoXaml.Contains("VerticalAlignment=\"Center\"", StringComparison.Ordinal),
            "System info must measure all wrapped rows, fit them before showing and center them without a scrollbar.");
        string powerSvc = Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareService.Power.cs");
        Check(powerSvc.Contains("_softwareGpuLimitW = watts;", StringComparison.Ordinal) &&
              powerSvc.Contains("info.RequestedW = software;", StringComparison.Ordinal),
            "A verified GPU power limit must survive refreshes when the driver keeps power.limit N/A.");
        Check(!sharedThemes.Contains("SplitOpenThemeAnimation", StringComparison.Ordinal) &&
              !sharedThemes.Contains("SplitCloseThemeAnimation", StringComparison.Ordinal) &&
              !sharedThemes.Contains("FadeInThemeAnimation", StringComparison.Ordinal) &&
              !sharedThemes.Contains("FadeOutThemeAnimation", StringComparison.Ordinal) &&
              !sharedThemes.Contains("DropDownGlyph.(winui:AnimatedIcon.State)", StringComparison.Ordinal) &&
              sharedThemes.Contains("x:Name=\"DialogShowingStates\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "MainWindow.xaml").Contains("<TransitionCollection />", StringComparison.Ordinal),
            "Dialogs, dropdowns and tooltips must avoid heavy built-in theme animations; page motion is handled by the reduced-motion-aware page transition.");

        string tray = Read("ClevoOpenControl.Views", "Windows", "TrayMenuWindow.xaml.cs");
        Check(tray.IndexOf("PlaceAtAnchor();", StringComparison.Ordinal) is int trayPlace && trayPlace >= 0 &&
              trayPlace < tray.IndexOf("WindowHelper.Show(this);", StringComparison.Ordinal) &&
              tray.IndexOf("PlaceAtAnchor();", trayPlace + 1) > tray.IndexOf("WindowHelper.Show(this);", StringComparison.Ordinal) &&
              !tray.Contains("RootGrid.Opacity = 0", StringComparison.Ordinal),
            "The tray menu must be positioned both before and immediately after Show so WinUI cannot override its anchor.");
        Check(windowHelper.Contains("ApplyBorderlessFrame(hwnd, layered);", StringComparison.Ordinal) &&
              windowHelper.Contains("style |= WsPopup;", StringComparison.Ordinal) &&
              windowHelper.Contains("DwmwaNcRenderingPolicy, DwmNcRenderingDisabled", StringComparison.Ordinal) &&
              windowHelper.Contains("DwmwaNcRenderingPolicy, DwmNcRenderingEnabled", StringComparison.Ordinal) &&
              windowHelper.Contains("DwmwaWindowCornerPreference, DwmWindowCornerRound", StringComparison.Ordinal) &&
              windowHelper.Contains("DwmwaBorderColor, DwmColorNone", StringComparison.Ordinal) &&
              windowHelper.Contains("SetLayeredWindowAttributes(hwnd, 0, 255, LwaAlpha)", StringComparison.Ordinal) &&
              windowHelper.Contains("SetWindowRgn", StringComparison.Ordinal) &&
              tray.Contains("WindowHelper.ApplyBorderlessRegion(this);", StringComparison.Ordinal),
            "Borderless tool windows must be WS_POPUP popups; DWM rounds opaque Windows 11 popups while layered OSD windows keep a region fallback.");

        string wrap = Read("ClevoOpenControl.UI", "Controls", "WrapPanel.cs");
        Check(wrap.Contains("availableLine + 0.5", StringComparison.Ordinal) &&
              wrap.Contains("finalSize.Width + 0.5", StringComparison.Ordinal) &&
              wrap.Contains("finalSize.Height + 0.5", StringComparison.Ordinal),
            "WrapPanel must tolerate fractional rounding so footer buttons are not pushed to a clipped second line.");
        string discrete = Read("ClevoOpenControl.Views", "Windows", "DiscreteGpuWindow.xaml.cs");
        Check(!discrete.Contains("QueueFitWindowHeight", StringComparison.Ordinal) &&
              discrete.Contains("WindowHelper.Configure(this, 624, 480, 562, 0,", StringComparison.Ordinal) &&
              discrete.Contains("WindowHelper.FitHeightToContent(this, RootGrid, minHeight: 480);", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Windows", "DiscreteGpuWindow.xaml").Contains("x:Name=\"ProcessScroll\" VerticalScrollBarVisibility=\"Auto\" HorizontalScrollBarVisibility=\"Disabled\"", StringComparison.Ordinal),
            "The discrete GPU window must keep its 480 DIP minimum and fit the outer window to the process list so the inner list stays the only vertical scrollbar.");

        Check(windowHelper.Contains("public static bool ShowOwned", StringComparison.Ordinal) &&
              windowHelper.Contains("SetWindowPos(dialogHwnd, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);", StringComparison.Ordinal) &&
              windowHelper.Contains("if (owned) CenterOnOwner(dialog, owner!);", StringComparison.Ordinal) &&
              windowHelper.Contains("else CenterOnScreen(dialog);", StringComparison.Ordinal) &&
              windowHelper.Contains("GetClientRect(windowHwnd, out var clientRect)", StringComparison.Ordinal) &&
              !Read("ClevoOpenControl.UI", "Controls", "DialogPlacement.cs").Contains("CenterOnOwner(dialog, owner);", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Windows", "SystemInfoWindow.xaml.cs").Contains("DialogPlacement.Show(this, owner);", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Controls", "CardHeaderControl.cs").Contains("ThemeService.ThemeApplied += OnThemeApplied;", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Controls", "VectorIcon.cs").Contains("ThemeService.ThemeApplied += OnThemeApplied;", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Windows", "ChangelogWindow.xaml").Contains("Style=\"{StaticResource DialogCardStyle}\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Windows", "ChangelogWindow.xaml").Contains("Margin=\"{StaticResource DialogContentMargin}\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Windows", "ChangelogWindow.xaml").Contains("Margin=\"{StaticResource DialogFooterMargin}\"", StringComparison.Ordinal) &&
              !Read("ClevoOpenControl.Views", "Windows", "ChangelogWindow.xaml").Contains("DividerStrokeColorDefaultBrush", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Windows", "ChangelogWindow.xaml.cs").Contains("resizable: false", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Themes", "AppResources.xaml").Contains("NavItemSelectedBackgroundBrush", StringComparison.Ordinal),
            "Dialogs must be centered with synchronous SetWindowPos and fit to client size; theme-following controls must subscribe to ThemeService.ThemeApplied and the changelog content must use the shared dialog card without a footer divider.");

        string changelogWindow = Read("ClevoOpenControl.Views", "Windows", "ChangelogWindow.xaml.cs");
        string interopValues = Read("ClevoOpenControl.Core", "Services", "WindowsInteropValues.cs");
        Check(windowHelper.Contains("DwmwaCloak", StringComparison.Ordinal) &&
              windowHelper.Contains("CloakFirstFrame(hwnd)", StringComparison.Ordinal) &&
              windowHelper.Contains("CompositionTarget.Rendered += OnRendered;", StringComparison.Ordinal) &&
              windowHelper.Contains("await window.Compositor.RequestCommitAsync();", StringComparison.Ordinal) &&
              windowHelper.Contains("new UiOneShot(TimeSpan.FromMilliseconds(FirstFrameCloakTimeoutMs)", StringComparison.Ordinal) &&
              windowHelper.Contains("private static void Uncloak(IntPtr hwnd)", StringComparison.Ordinal) &&
              interopValues.Contains("DwmwaCloak = 13", StringComparison.Ordinal),
            "New windows must be cloaked until their first visible rendered frame is committed so WinUI 3 cannot flash white/black empty frames, with a timeout fallback.");
        string changelogXaml = Read("ClevoOpenControl.Views", "Windows", "ChangelogWindow.xaml");
        int changelogScroll = changelogXaml.IndexOf("<ScrollViewer x:Name=\"ChangelogViewer\" Grid.Row=\"1\"", StringComparison.Ordinal);
        int changelogCard = changelogXaml.IndexOf("Style=\"{StaticResource DialogCardStyle}\"", StringComparison.Ordinal);
        Check(changelogScroll > 0 && changelogCard > changelogScroll &&
              changelogXaml.Contains("IsTabStop=\"False\"", StringComparison.Ordinal) &&
              changelogXaml.Contains("PreviewKeyDown=\"RootGrid_PreviewKeyDown\"", StringComparison.Ordinal) &&
              !changelogXaml.Contains("ChangelogViewer_PreviewKeyDown", StringComparison.Ordinal) &&
              changelogWindow.Contains("CloseButton.Focus(FocusState.Programmatic);", StringComparison.Ordinal) &&
              !changelogWindow.Contains("ChangelogViewer.Focus", StringComparison.Ordinal),
            "The changelog scroll viewer must wrap the card at the window edge and leave keyboard focus on Close, so the expanded ScrollBar cannot overlay or clip wrapped text.");
        Check(changelogWindow.Contains("_markdown = ChangelogService.LoadCurrentRelease();", StringComparison.Ordinal) &&
              changelogWindow.Contains("RenderDocumentIfThemeChanged()", StringComparison.Ordinal) &&
              changelogWindow.Contains("if (_rendered && _renderedDark == dark) return;", StringComparison.Ordinal) &&
              changelogWindow.Contains("WindowHelper.FitHeightToContent(this, RootGrid, maxHeight: 541, minHeight: 240, fitScroll: ChangelogViewer);", StringComparison.Ordinal) &&
              CountIn(changelogWindow, "RenderDocument();") == 2 &&
              !changelogWindow.Contains("RenderDocument() => MarkdownRenderer.RenderInto", StringComparison.Ordinal),
            "The changelog window must load and render only the current version's notes once, fit its height to that content, and only rebuild when the theme really changes.");

        string mainTitleXaml = Read("ClevoOpenControl", "MainWindow.xaml");
        string mainTitleCode = Read("ClevoOpenControl", "MainWindow.xaml.cs");
        Check(mainTitleXaml.Contains("<TitleBar x:Name=\"AppTitleBar\"", StringComparison.Ordinal) &&
              mainTitleXaml.Contains("<TitleBar.LeftHeader>", StringComparison.Ordinal) &&
              mainTitleXaml.Contains("x:Name=\"TitleAppName\"", StringComparison.Ordinal) &&
              mainTitleXaml.Contains("x:Name=\"TitleAltName\"", StringComparison.Ordinal) &&
              mainTitleXaml.Contains("x:Name=\"TitleVersion\"", StringComparison.Ordinal) &&
              mainTitleXaml.Contains("<TitleBar.RightHeader>", StringComparison.Ordinal) &&
              mainTitleXaml.Contains("Source=\"ms-appx:///Assets/logo.png\" Width=\"18\" Height=\"18\"", StringComparison.Ordinal) &&
              !mainTitleXaml.Contains("TitleBar.IconSource", StringComparison.Ordinal) &&
              !mainTitleXaml.Contains("CaptionButtonStyle", StringComparison.Ordinal) &&
              mainTitleCode.Contains("titleBar: AppTitleBar", StringComparison.Ordinal) &&
              !mainTitleCode.Contains("IsOverTitleBarButton", StringComparison.Ordinal) &&
              windowHelper.Contains("window.ExtendsContentIntoTitleBar = true;", StringComparison.Ordinal) &&
              windowHelper.Contains("window.SetTitleBar(titleBar);", StringComparison.Ordinal) &&
              windowHelper.Contains("TitleBarHeightOption.Tall", StringComparison.Ordinal) &&
              windowHelper.Contains("TitleBarTheme.Dark", StringComparison.Ordinal) &&
              windowHelper.Contains("appWindow.SetIcon(iconPath)", StringComparison.Ordinal),
            "Windows must use the WinUI TitleBar control with system caption buttons, Tall height, theme sync and an explicit app icon.");
        Check(CountIn(mainTitleXaml, "controls:OpticalText.Center=\"True\"") == 4 &&
              !mainTitleXaml.Contains("BlockLineHeight", StringComparison.Ordinal) &&
              mainTitleXaml.Contains("VerticalAlignment=\"Center\" Margin=\"14,0,0,0\" Spacing=\"6\"", StringComparison.Ordinal) &&
              !mainTitleXaml.Contains("Margin=\"8,0,0,0\"") &&
              !mainTitleXaml.Contains("Margin=\"10,0,0,0\"", StringComparison.Ordinal) &&
              mainTitleXaml.Contains("ButtonBackgroundPointerOver\" Color=\"{ThemeResource GlyphButtonBackgroundPointerOverColor}\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Themes", "AppResources.xaml").Contains("GlyphButtonBackgroundPointerOverColor", StringComparison.Ordinal) &&
              windowHelper.Contains("windowStyle &= ~WsMinimizeBox", StringComparison.Ordinal) &&
              windowHelper.Contains("windowStyle &= ~WsMaximizeBox", StringComparison.Ordinal),
            "The title bar content must be left-aligned/stretched, glyph button hover must stay visible in light mode and caption buttons must match Minimize/Maximize flags.");
        foreach (string dialogName in new[] { "ChangelogWindow", "ColorPickerWindow", "DiscreteGpuWindow", "DonationWindow", "FirstRunNoticeWindow", "HardwareNoticeWindow", "SystemInfoWindow" })
        {
            Check(Read("ClevoOpenControl.Views", "Windows", dialogName + ".xaml").Contains("<TitleBar x:Name=\"DialogTitleBar\"", StringComparison.Ordinal) &&
                  Read("ClevoOpenControl.Views", "Windows", dialogName + ".xaml.cs").Contains("titleBar: DialogTitleBar", StringComparison.Ordinal),
                $"{dialogName} must use the WinUI TitleBar control and keep system caption buttons.");
        }
        Check(Read("ClevoOpenControl.SetupHelper", "SetupWindow.xaml").Contains("<TitleBar x:Name=\"DialogTitleBar\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.SetupHelper", "SetupWindow.xaml.cs").Contains("titleBar: DialogTitleBar", StringComparison.Ordinal),
            "The setup helper must use the WinUI TitleBar control and keep system caption buttons.");

        string dashboardInit = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs");
        Check(dashboardInit.Contains("PrepareInitialLayout();", StringComparison.Ordinal) &&
              dashboardInit.Contains("Builds the capability-gated card skeleton synchronously", StringComparison.Ordinal),
            "The dashboard must build its card skeleton before the initial window height is measured.");

        string mainWindowCode = Read("ClevoOpenControl", "MainWindow.xaml.cs");
        Check(mainWindowCode.Contains("WindowHelper.SetMaximized(this, _lastMaximized);", StringComparison.Ordinal) &&
              mainWindowCode.Contains("pageScroll.ChangeView(null, 0d, null, true);", StringComparison.Ordinal) &&
              mainWindowCode.Contains("TitleAppName.Text = loc[\"App.Name\"];", StringComparison.Ordinal) &&
              mainWindowCode.Contains("AutomationProperties.SetName(AppTitleBar, loc[\"App.Name\"]);", StringComparison.Ordinal) &&
              !mainWindowCode.Contains("ToolTipService.SetToolTip(NavDashboard", StringComparison.Ordinal),
            "Tray restore must reapply the maximized state, the TitleBar identity must follow the language and visible nav labels must not duplicate tooltips.");

        string dashboard = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs");
        Check(dashboard.Contains("await Task.Run(ReadDashboard)", StringComparison.Ordinal) &&
              dashboard.Contains("ApplyDashboard(read, cap)", StringComparison.Ordinal),
            "Dashboard navigation must load hardware readings off the UI thread.");
        string misc = Read("ClevoOpenControl.Views", "Pages", "MiscPage.xaml.cs");
        Check(misc.Contains("await Task.Run(", StringComparison.Ordinal) &&
              !misc.Contains("private void ReadFirmware()", StringComparison.Ordinal),
            "Misc firmware reads must not block the UI thread.");
        foreach (string dialog in new[] { "HardwareNoticeWindow", "ColorPickerWindow", "DonationWindow", "FirstRunNoticeWindow", "ChangelogWindow" })
        {
            string code = Read("ClevoOpenControl.Views", "Windows", dialog + ".xaml.cs");
            Check(!code.Contains("FitHeightOnLoaded", StringComparison.Ordinal) &&
                  code.Contains("FitHeightToContent(this, RootGrid", StringComparison.Ordinal),
                $"{dialog} must fit its height before showing instead of resizing the visible window.");
        }
        string placement = Read("ClevoOpenControl.UI", "Controls", "DialogPlacement.cs");
        Check(!placement.Contains("root.Loaded +=", StringComparison.Ordinal),
            "Dialogs must not be re-centered after they become visible.");
        string firstRun = Read("ClevoOpenControl.Views", "Windows", "FirstRunNoticeWindow.xaml");
        Check(firstRun.Contains("BringIntoViewOnFocusChange=\"False\"", StringComparison.Ordinal),
            "Initial dialog focus must not animate-scroll the notice checklist.");
        string lightingXaml = Read("ClevoOpenControl.Views", "Pages", "LightingPage.xaml");
        string lightingCode = Read("ClevoOpenControl.Views", "Pages", "LightingPage.xaml.cs");
        Check(!lightingXaml.Contains("StretchRows=\"True\"", StringComparison.Ordinal) &&
              lightingXaml.Contains("x:Name=\"KeyboardPreviewHost\"", StringComparison.Ordinal) &&
              lightingXaml.Contains("x:Name=\"LightBarPreviewHost\"", StringComparison.Ordinal) &&
              lightingCode.Contains("SyncPreviewHeights()", StringComparison.Ordinal) &&
              lightingCode.Contains("bool keyboardVisible =", StringComparison.Ordinal) &&
              lightingCode.Contains("SetDescendantsEnabled(panel, enabled);", StringComparison.Ordinal) &&
              !lightingCode.Contains("panel.Opacity == opacity && panel.IsHitTestVisible == enabled) return;", StringComparison.Ordinal),
            "Keyboard and light-bar previews must share a height without stretching the shorter card, and disabled palettes must stay fully disabled.");
        string trend = Read("ClevoOpenControl.UI", "Controls", "TrendChart.cs");
        Check(trend.Contains("TrendHistoryRules.PartitionAndDecimate(seriesValues[series], _totalSeconds, sampleLimit)", StringComparison.Ordinal),
            "Trend charts must partition gaps and decimate long ranges before building polylines.");

        string cooling = Read("ClevoOpenControl.Views", "Pages", "CoolingPage.xaml");
        Check(cooling.Contains("FanEditorColumn\" Width=\"284\"", StringComparison.Ordinal) &&
              cooling.CountOccurrences("<ColumnDefinition Width=\"80\" />") == 6 &&
              cooling.Contains("x:Name=\"FanSelectorCombo\" Grid.Column=\"1\" Width=\"160\"", StringComparison.Ordinal),
            "Fan-curve headers and the fan selector need enough width for the localized Chinese labels.");
        string coolingCode = Read("ClevoOpenControl.Views", "Pages", "CoolingPage.xaml.cs");
        Check(coolingCode.Contains("FanOffsetToggle.IsOn || canSelectCustom", StringComparison.Ordinal) &&
              coolingCode.Contains("HasTurboFanSwitch || cap.HasFanOffsetControl", StringComparison.Ordinal),
            "Cooling capability gating must include fan offset and keep an active offset switch usable.");
        Check(cooling.Contains("x:Name=\"AntiDustCard\"", StringComparison.Ordinal) &&
              cooling.Contains("x:Name=\"AntiDustToggle\"", StringComparison.Ordinal) &&
              coolingCode.Contains("HasAntiDustFan", StringComparison.Ordinal) &&
              coolingCode.Contains("Features.AntiDust", StringComparison.Ordinal) &&
              coolingCode.Contains("feature.SetState(", StringComparison.Ordinal),
            "Fan dust cleaning must be gated on the WMI 96 bit 7 capability.");
        string fanModels = Read("ClevoOpenControl.Views", "Models", "FanModels.cs");
        Check(fanModels.Contains("HasLegacyClevoEc", StringComparison.Ordinal) &&
              fanModels.Contains("// The legacy EC only accepts Auto and full-speed Max.", StringComparison.Ordinal) &&
              fanModels.Contains("options.Add(new FanOption { Mode = FanMode.Max, Label = loc[\"FanMode.Max\"] });\n            return options;", StringComparison.Ordinal),
            "Legacy EC fan options must only offer Auto and Max.");

        string settings = Read("ClevoOpenControl.Views", "Pages", "SettingsPage.xaml");
        Check(settings.Contains("<x:Double x:Key=\"SettingsFieldWidth\">196</x:Double>", StringComparison.Ordinal) &&
              settings.CountOccurrences("Width=\"{StaticResource SettingsFieldWidth}\"") == 7 &&
              settings.CountOccurrences("<ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"Auto\"/>") == 16 &&
              settings.CountOccurrences("Style=\"{StaticResource CompactAppButtonStyle}\" HorizontalAlignment=\"Stretch\"") == 9 &&
              !settings.Contains("UniformGrid Rows=\"1\" HorizontalAlignment=\"Left\"", StringComparison.Ordinal),
            "Settings ComboBoxes and action buttons must share aligned widths while staying compact.");

        string gpu = Read("ClevoOpenControl.Views", "Windows", "DiscreteGpuWindow.xaml.cs");
        Check(gpu.Contains("AppWindow.Closing +=", StringComparison.Ordinal) &&
              gpu.Contains("if (_busy)", StringComparison.Ordinal) &&
              gpu.Contains("args.Cancel = true;", StringComparison.Ordinal),
            "The Discrete GPU window must cancel system caption close requests while busy.");

        string main = Read("ClevoOpenControl", "MainWindow.xaml.cs");
        Check(!main.Contains("_autoFitSize = null;", StringComparison.Ordinal) &&
              main.Contains("bannerHeight", StringComparison.Ordinal) &&
              main.Contains("WindowHelper.ResizeClientHeight(this, MeasureDashboardHeight(width), MinimumContentHeight, maxHeight)", StringComparison.Ordinal) &&
              main.Contains("MeasureDashboardHeight(width)", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Controls", "WindowHelper.cs").Contains("public static double ResizeClientHeight(Window window, double clientHeight", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Controls", "WindowHelper.cs").Contains("DialogGeometry.FitHeightPixels(", StringComparison.Ordinal) &&
              !main.Contains("+ 1, maxHeight") &&
              !main.Contains("FitHeightSlackDip"),
            "Language changes must keep auto-fit active, count the update banner and add the exact non-client frame pixels without fixed slack so the fitted dashboard has no stray scroll range.");
        string osd = Read("ClevoOpenControl.UI", "Services", "OsdService.cs");
        Check(!osd.Contains("DesktopAcrylicBackdrop", StringComparison.Ordinal) &&
              !osd.Contains("SystemBackdrop", StringComparison.Ordinal) &&
              osd.Contains("UpdateLayeredWindow", StringComparison.Ordinal) &&
              osd.Contains("AcSrcAlpha", StringComparison.Ordinal) &&
              osd.Contains("RenderTargetBitmap", StringComparison.Ordinal) &&
              osd.Contains("WsExLayered", StringComparison.Ordinal) &&
              osd.Contains("_fadeStartTick", StringComparison.Ordinal) &&
              osd.Contains("_icon = new VectorIcon", StringComparison.Ordinal) &&
              osd.Contains("_slash = new VectorIcon", StringComparison.Ordinal) &&
              !osd.Contains("FontFamily", StringComparison.Ordinal) &&
              !osd.Contains("Width = 26,", StringComparison.Ordinal) &&
              osd.Contains("MeasureCard();", StringComparison.Ordinal) &&
              osd.Contains("HorizontalAlignment = HorizontalAlignment.Center,", StringComparison.Ordinal),
            "The OSD must render the card into a premultiplied bitmap and present it through a per-pixel-alpha UpdateLayeredWindow host so rounded corners stay anti-aliased while keeping original glyph sizes, centered text blocks and a content-hugging card layout.");
        Check(!osd.Contains("GetForegroundWindow", StringComparison.Ordinal) &&
              !osd.Contains("GetWindowRect", StringComparison.Ordinal) &&
              osd.Contains("WindowHelper.IsMinimized", StringComparison.Ordinal) &&
              osd.Contains("GetCursorPos", StringComparison.Ordinal) &&
              osd.Contains("GetDpiForMonitor", StringComparison.Ordinal) &&
              osd.Contains("OsdGeometry.BottomCenter", StringComparison.Ordinal) &&
              osd.Contains("RasterizationScale", StringComparison.Ordinal),
            "OSD placement must ignore a minimized owner, follow the cursor monitor, use target-monitor DPI and pure placement math.");
        Check(osd.Contains("AppWindow.Show(false);", StringComparison.Ordinal) &&
              !osd.Contains("AppWindow.Show();", StringComparison.Ordinal) &&
              osd.Contains("WsExNoActivate", StringComparison.Ordinal) &&
              osd.Contains("SwShowNoActivate", StringComparison.Ordinal),
            "The OSD must show without activating so it never pushes the main window into the background.");
        Check(osd.Contains("LockKeysChanged?.Invoke(this, state)", StringComparison.Ordinal) &&
              osd.Contains("_lockKeys.Toggle(vk)", StringComparison.Ordinal) &&
              osd.Contains("public bool TryGetLockKeys(out LockKeyStates state)", StringComparison.Ordinal) &&
              osd.Contains("UiThread.Enqueue(() =>", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Services", "UiThread.cs").Contains("public static bool Enqueue(Action action)", StringComparison.Ordinal) &&
              !osd.Contains("GetKeyState(0x14)", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs")
                  .Contains("osd.LockKeysChanged += OnLockKeysChanged;", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs")
                  .Contains("osd.TryGetLockKeys(out var tracked)", StringComparison.Ordinal),
            "Lock key OSD and dashboard indicators must update from the key event without reading the stale queue state, and hook callbacks must defer UI work.");
        int renderAt = osd.IndexOf("await bitmap.RenderAsync(_card, renderWidth, renderHeight);", StringComparison.Ordinal);
        int showAt = osd.IndexOf("if (!_overlay.Show(place, 0)) return;", StringComparison.Ordinal);
        Check(renderAt >= 0 && showAt > renderAt &&
              osd.Contains("int renderWidth = Math.Max(1, (int)Math.Round(place.Width / hostScale));", StringComparison.Ordinal) &&
              osd.Contains("RasterizationScale", StringComparison.Ordinal) &&
              osd.Contains("FadeTo(0, OsdGeometry.WindowAlpha(_opacityPercent), OsdLayout.FadeInMs, fadeIn: true);", StringComparison.Ordinal),
            "The OSD must render the card in render-host DIPs (not double-scaled physical pixels), keep bitmap and overlay rect identical, and fade in after placement.");
        Check(osd.Contains("BorderThickness = new Thickness(0),", StringComparison.Ordinal) &&
              !osd.Contains("BorderBrush = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF))", StringComparison.Ordinal) &&
              osd.Contains("_root = new Grid();", StringComparison.Ordinal) &&
              !osd.Contains("_root = new Grid { Background = cardBackground }", StringComparison.Ordinal) &&
              osd.Contains("CornerRadius = new CornerRadius(OsdLayout.CardCornerRadius),", StringComparison.Ordinal) &&
              osd.Contains("MinWidth = OsdLayout.MinWidthDip,", StringComparison.Ordinal) &&
              osd.Contains("Height = OsdLayout.CardHeightDip,", StringComparison.Ordinal) &&
              !osd.Contains("Width = CardWidthDip,", StringComparison.Ordinal) &&
              osd.Contains("WindowHelper.Configure(this, (int)OsdLayout.InitialWidthDip, (int)OsdLayout.CardHeightDip, resizable: false, showInTaskbar: false, showMinimize: false,", StringComparison.Ordinal) &&
              osd.Contains("center: false, backdrop: false, border: false, layered: false);", StringComparison.Ordinal) &&
              osd.Contains("WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopMost", StringComparison.Ordinal) &&
              osd.Contains("OsdGlyphs.CapsLock", StringComparison.Ordinal) &&
              osd.Contains("OsdGlyphs.NumLock", StringComparison.Ordinal) &&
              osd.Contains("OsdGlyphs.ScrollLock", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Controls", "VectorIconData.cs")
                  .Contains("VectorIconKind.OsdCaps => IconGlyph.Fill(\"M 13.53 14", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Controls", "VectorIconData.cs")
                  .Contains("VectorIconKind.OsdNum => IconGlyph.Fill(\"M 8.1 0", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Controls", "VectorIconData.cs")
                  .Contains("VectorIconKind.OsdScroll => IconGlyph.Fill(\"M 2.67 13.23", StringComparison.Ordinal),
            "The OSD card must keep a fixed height, hug content width, render lock glyphs from the unified vector table and keep the render host root transparent for per-pixel alpha corners.");
        string helper = Read("ClevoOpenControl.UI", "Controls", "WindowHelper.cs");
        string osdSource = Read("ClevoOpenControl.UI", "Services", "OsdService.cs");
        Check(!osdSource.Contains("extern IntPtr CreateRoundRectRgn", StringComparison.Ordinal) &&
              !osdSource.Contains("extern int SetWindowRgn", StringComparison.Ordinal) &&
              osdSource.Contains("CreateDIBSection", StringComparison.Ordinal) &&
              osdSource.Contains("UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,", StringComparison.Ordinal) &&
              helper.Contains("[DllImport(\"gdi32.dll\")] private static extern IntPtr CreateRoundRectRgn", StringComparison.Ordinal),
            "The OSD must present a per-pixel-alpha DIB through UpdateLayeredWindow instead of a 1-bit SetWindowRgn mask, which cannot anti-alias rounded corners; borderless window regions remain available in WindowHelper.");
        Check(helper.Contains("DwmwaBorderColor, DwmColorNone", StringComparison.Ordinal) &&
              helper.Contains("DwmwaNcRenderingPolicy, DwmNcRenderingDisabled", StringComparison.Ordinal) &&
              helper.Contains("style |= WsPopup;", StringComparison.Ordinal) &&
              helper.Contains("if (changed) ResizePixels(window, outerWidth, pixelHeight);", StringComparison.Ordinal) &&
              helper.Contains("if (changed) CenterAfterFit(window, outerWidth, pixelHeight, scale);", StringComparison.Ordinal),
            "Borderless windows must be layered WS_POPUP windows without a DWM frame; height fitting must only resize and recenter on change.");

        // Hidden InfoBars keep their margin unless the element itself is collapsed, which
        // shifts the first card down by 12 px per closed bar and breaks page-to-page alignment.
        var pageFiles = Directory.GetFiles(Path.Combine(Root, "ClevoOpenControl.Views", "Pages"), "*.xaml")
            .Concat(Directory.GetFiles(Path.Combine(Root, "ClevoOpenControl.Views", "Windows"), "*.xaml"));
        int infoBars = 0;
        foreach (string file in pageFiles)
        {
            foreach (string line in File.ReadAllLines(file))
            {
                if (!line.Contains("<InfoBar ", StringComparison.Ordinal)) continue;
                infoBars++;
                Check(line.Contains("Visibility=\"{x:Bind ", StringComparison.Ordinal) &&
                      line.Contains("IsOpen", StringComparison.Ordinal) &&
                      line.Contains("Mode=OneWay", StringComparison.Ordinal),
                    $"{Path.GetFileName(file)} has an InfoBar without a self-collapsing x:Bind Visibility binding.");
            }
        }
        Check(infoBars >= 10, "Expected the page InfoBars to be covered by the collapse check.");

        var compiledBindingFiles = Directory.GetFiles(Path.Combine(Root, "ClevoOpenControl.Views", "Pages"), "*.xaml")
            .Concat(Directory.GetFiles(Path.Combine(Root, "ClevoOpenControl.Views", "Windows"), "*.xaml"))
            .Concat(Directory.GetFiles(Path.Combine(Root, "ClevoOpenControl.UI", "Controls"), "*.xaml"));
        int legacyBindings = 0, compiledBindings = 0;
        foreach (string file in compiledBindingFiles)
        {
            string text = File.ReadAllText(file);
            legacyBindings += text.Split("{Binding").Length - 1;
            compiledBindings += text.Split("{x:Bind").Length - 1;
        }
        string sharedThemeText = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        legacyBindings += sharedThemeText.Split("{Binding").Length - 1;
        Check(legacyBindings <= 9 && compiledBindings >= 140,
            $"Page, window and control XAML must use compiled bindings; found {legacyBindings} legacy and {compiledBindings} x:Bind usages.");

        string osdService = Read("ClevoOpenControl.UI", "Services", "OsdService.cs");
        Check(osdService.Contains("BorderThickness = new Thickness(0),", StringComparison.Ordinal) &&
              !osdService.Contains("BorderBrush = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF))", StringComparison.Ordinal),
            "The OSD card must not draw a light border ring around the window.");
        string trayXaml = Read("ClevoOpenControl.UI", "Controls", "TrayMenuContent.xaml");
        Check(trayXaml.Contains("BorderThickness=\"0\" CornerRadius=\"{ThemeResource OverlayCornerRadius}\"", StringComparison.Ordinal),
            "The tray menu must not draw a light border ring around the window.");

        string powerCode = Read("ClevoOpenControl.Views", "Pages", "PowerPage.xaml.cs");
        Check(powerCode.Contains("GpuCurrentLimitValue.Text = FormatWatts(current);", StringComparison.Ordinal) &&
              powerCode.Contains("GpuMaxLimitValue.Text = FormatWatts(limit.MaxW);", StringComparison.Ordinal) &&
              powerCode.Contains("GpuLimitSlider.Value = current;", StringComparison.Ordinal) &&
              powerCode.Contains("_gpuInfo = info is { IsConfigurable: true } ? info : null;", StringComparison.Ordinal) &&
              powerCode.Contains("double value = Math.Clamp(info.DefaultW, info.MinW, info.MaxW);", StringComparison.Ordinal) &&
              !powerCode.Contains("ApplyGpuLimitAsync(info.DefaultW", StringComparison.Ordinal) &&
              !powerCode.Contains("requested ?? info.CurrentW", StringComparison.Ordinal) &&
              !powerCode.Contains("GpuLimitCard.Visibility = Visibility.Visible;\n        GpuLimitCard.IsHitTestVisible = false;", StringComparison.Ordinal),
            "GPU power card must show the active current limit and maximum, start the slider at the current limit, reset the draft, and stay hidden until configurable.");
        string powerXaml = Read("ClevoOpenControl.Views", "Pages", "PowerPage.xaml");
        Check(powerXaml.Contains("x:Name=\"GpuMaxLimitLabel\"", StringComparison.Ordinal) &&
              powerXaml.Contains("x:Name=\"GpuMaxLimitValue\"", StringComparison.Ordinal),
            "The GPU power card must provide a dedicated Maximum readout.");
        Check(powerXaml.Contains("x:Name=\"AspmCombo\"", StringComparison.Ordinal) &&
              powerXaml.Contains("x:Name=\"AspmRow\"", StringComparison.Ordinal) &&
              powerCode.Contains("HasPcieAspmControl", StringComparison.Ordinal) &&
              powerCode.Contains("Features.PcieAspm", StringComparison.Ordinal) &&
              powerCode.Contains("feature.SetState(", StringComparison.Ordinal),
            "PCIe ASPM must be gated on the firmware capability and write through the active power plan.");
        string appSource = Read("ClevoOpenControl", "App.xaml.cs");
        string dashboardCode = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs");
        Check(appSource.Contains("ApplyAirplaneHotkeySetting", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "FnHotkeyActionService.cs")
                  .Contains("AirplaneHotkeyDisabled", StringComparison.Ordinal) &&
              dashboardCode.Contains("ShowAirplaneControl", StringComparison.Ordinal) &&
              dashboardCode.Contains("Features.AirplaneMode", StringComparison.Ordinal) &&
              dashboardCode.Contains("Controls.Airplane.NoWireless", StringComparison.Ordinal) &&
              dashboardCode.Contains("IsEnabled = enabled", StringComparison.Ordinal),
            "Airplane hotkey handling and the disabled UI toggle must cover platforms without WMI 122 bit 6.");
        foreach (string lang in new[] { "en.json", "zh-Hans.json", "zh-Hant.json" })
        {
            string json = Read("ClevoOpenControl", "Assets", "Lang", lang);
            Check(json.Contains("\"Power.GpuMaxLimit\"", StringComparison.Ordinal) &&
                  !json.Contains("\"Driver limit\"", StringComparison.Ordinal),
                $"{lang} must label the GPU card with current, maximum and default limits.");
        }

        string gpuXaml = Read("ClevoOpenControl.Views", "Windows", "DiscreteGpuWindow.xaml");
        Check(gpuXaml.IndexOf("x:Name=\"AutoRefreshToggle\"", StringComparison.Ordinal) is int autoToggle && autoToggle >= 0 &&
              gpuXaml.IndexOf("x:Name=\"AutoRefreshLabel\"", StringComparison.Ordinal) > autoToggle &&
              !gpuXaml.Contains("Grid.Row=\"1\" Grid.ColumnSpan=\"2\"", StringComparison.Ordinal) &&
              !gpuXaml.Contains("Margin=\"8,8,0,0\"", StringComparison.Ordinal),
            "The Discrete GPU auto-refresh toggle and label must sit inline before Refresh and footer buttons must not add leading gaps.");
        string toggleTemplate = Block(shared, "<Style TargetType=\"ToggleSwitch\">");
        Check(toggleTemplate.Contains("x:Name=\"MixedStates\"", StringComparison.Ordinal) &&
              toggleTemplate.Contains("x:Name=\"MixedTrack\"", StringComparison.Ordinal) &&
              toggleTemplate.Contains("<Thumb x:Name=\"SwitchThumb\"", StringComparison.Ordinal),
            "The ToggleSwitch template must keep its input thumb and provide the mixed-state dash.");
        string mainXaml = Read("ClevoOpenControl", "MainWindow.xaml");
        string traySource = Read("ClevoOpenControl.UI", "Controls", "TrayMenuContent.xaml.cs");
        Check(mainXaml.Contains("<controls:VectorIcon Kind=\"NavPower\"", StringComparison.Ordinal) &&
              mainXaml.Contains("<controls:VectorIcon Kind=\"NavHome\"", StringComparison.Ordinal) &&
              !mainXaml.Contains("<controls:VectorIcon Kind=\"Power\"", StringComparison.Ordinal) &&
              mainXaml.Contains("<controls:VectorIcon Kind=\"NavCooling\"", StringComparison.Ordinal) &&
              mainXaml.Contains("<controls:VectorIcon x:Name=\"ThemeIcon\" Kind=\"ThemeSystem\"", StringComparison.Ordinal) &&
              mainXaml.Contains("<controls:VectorIcon Kind=\"Warning\"", StringComparison.Ordinal) &&
              traySource.Contains("VectorIconKind.ModePerformance", StringComparison.Ordinal) &&
              traySource.Contains("VectorIconKind.ModeQuiet", StringComparison.Ordinal) &&
              traySource.Contains("VectorIconKind.TrayExit", StringComparison.Ordinal) &&
              traySource.Contains("VectorIconKind.ModeEntertainment", StringComparison.Ordinal) &&
              traySource.Contains("VectorIconKind.Check", StringComparison.Ordinal) &&
              !traySource.Contains("\\uE9D2") && !traySource.Contains("\\uE7E8") &&
              !traySource.Contains("FontIcon") && !mainXaml.Contains("FluentIcon"),
            "Sidebar, tray and title-bar icons must use the unified VectorIcon table instead of font glyphs or a second icon control.");
        string appThemes = Read("ClevoOpenControl.UI", "Themes", "AppResources.xaml");
        string navTemplate = Block(appThemes, "<Style x:Key=\"NavItemStyle\"");
        Check(!navTemplate.Contains("<ColumnDefinition Width=\"4\" />", StringComparison.Ordinal) &&
              navTemplate.Contains("HorizontalContentAlignment=\"{TemplateBinding HorizontalContentAlignment}\"", StringComparison.Ordinal) &&
              navTemplate.Contains("IsHitTestVisible=\"False\"", StringComparison.Ordinal) &&
              navTemplate.Contains("BorderThickness=\"0\"", StringComparison.Ordinal) &&
              !navTemplate.Contains("Bd.BorderBrush", StringComparison.Ordinal) &&
              !appThemes.Contains("NavItemSelectedBorderBrush", StringComparison.Ordinal),
            "Nav item content must be centered across the full item without a reserved indicator column or selected border.");
        Check(powerXaml.Contains("controls:ToggleSwitchMixed.IsMixed=\"{x:Bind IsMixed}\"", StringComparison.Ordinal) &&
              !powerXaml.Contains("OffMark", StringComparison.Ordinal),
            "Core parking switches must use the mixed visual state instead of a dead OffContent binding.");

        Check(coolingCode.Contains("var gridBrush = ThemeResources.Brush(FanCurveCanvas, \"ControlStrokeColorDefaultBrush\"", StringComparison.Ordinal) &&
              !coolingCode.Contains("StrokeDashArray = new DoubleCollection { 3, 4 }", StringComparison.Ordinal),
            "The fan curve background must use a neutral solid grid, not blue dashed lines.");
        string themes = Read("ClevoOpenControl.UI", "Controls", "ThemeResources.cs");
        Check(themes.Contains("AccentFillColorForTheme(dark)", StringComparison.Ordinal),
            "Code-created accent brushes must resolve the active dark or light accent shade.");

        string trendChart = Read("ClevoOpenControl.UI", "Controls", "TrendChart.cs");
        string markdownCode = Read("ClevoOpenControl.UI", "Controls", "MarkdownRenderer.cs");
        Check(!trendChart.Contains("11.5", StringComparison.Ordinal) && !coolingCode.Contains("11.5", StringComparison.Ordinal) &&
              trendChart.Contains("const double fontSize = 12;", StringComparison.Ordinal) &&
              markdownCode.Contains("target.FontFamily = ResolveFont();", StringComparison.Ordinal) &&
              markdownCode.Contains("target.FontSize = 13;", StringComparison.Ordinal) &&
              shared.Contains("x:Key=\"DialogButtonStyle\"", StringComparison.Ordinal) &&
              shared.Contains("Value=\"{StaticResource AppFontFamily}\"", StringComparison.Ordinal) &&
              !shared.Contains("ScaleTransform", StringComparison.Ordinal),
            "WinUI text surfaces must use integer sizes, the app font stack and no unnecessary scale transform.");

        string processPower = Read("ClevoOpenControl.Core", "Services", "ProcessPowerService.cs");
        string systemNative = Read("ClevoOpenControl.Core", "Services", "SystemNative.cs");
        string win32Source = Read("native", "crates", "coc-win32", "src", "lib.rs");
        Check(processPower.Contains("TrimWorkingSet()", StringComparison.Ordinal) &&
              processPower.Contains("SystemNative.SetProcessBackground", StringComparison.Ordinal) &&
              processPower.Contains("SystemNative.TrimProcessWorkingSet", StringComparison.Ordinal) &&
              !processPower.Contains("DllImport", StringComparison.Ordinal) &&
              systemNative.Contains("coc_process_set_background", StringComparison.Ordinal) &&
              systemNative.Contains("coc_process_trim_working_set", StringComparison.Ordinal) &&
              win32Source.Contains("windows_sys::Win32::System::Threading::", StringComparison.Ordinal) &&
              win32Source.Contains("SetProcessWorkingSetSize", StringComparison.Ordinal) &&
              win32Source.Contains("ProcessMemoryPriority", StringComparison.Ordinal) &&
              win32Source.Contains("MEMORY_PRIORITY_VERY_LOW", StringComparison.Ordinal) &&
              win32Source.Contains("GetLastInputInfo", StringComparison.Ordinal) &&
              win32Source.Contains("GetSystemPowerStatus", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Services", "AppRuntimeController.cs").Contains("ScheduleWorkingSetTrim", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "MainWindow.xaml.cs").Contains("MaxWindowHeight(workArea)", StringComparison.Ordinal) &&
              !Read("ClevoOpenControl", "MainWindow.xaml.cs").Contains("Math.Max(480, workArea.Height - 24)", StringComparison.Ordinal),
            "Hidden tray windows must trim the working set and lower memory priority through the windows-sys native helpers, and all height clamps must share the small-screen floor.");
        string efficiencyApp = Read("ClevoOpenControl", "App.xaml.cs");
        string runtimeController = Read("ClevoOpenControl.UI", "Services", "AppRuntimeController.cs");
        string runtimePolicy = Read("ClevoOpenControl.Core", "Services", "RuntimePolicy.cs");
        string efficiencySettings = Read("ClevoOpenControl.Views", "Pages", "SettingsPage.xaml");
        string efficiencySettingsCode = Read("ClevoOpenControl.Views", "Pages", "SettingsPage.xaml.cs");
        Check(efficiencyApp.Contains("new AppRuntimeController(", StringComparison.Ordinal) &&
              efficiencyApp.Contains("AppServices.Runtime = _runtime;", StringComparison.Ordinal) &&
              efficiencyApp.Contains("AppServices.Settings.SettingsChanged += OnSettingsChanged;", StringComparison.Ordinal) &&
              efficiencyApp.Contains("_runtime?.NotifyFanWorkChanged();", StringComparison.Ordinal) &&
              !efficiencyApp.Contains("UpdateTelemetryActivity") &&
              !efficiencyApp.Contains("_efficiencyTimer") &&
              helper.Contains("public static bool IsAppForeground()", StringComparison.Ordinal) &&
              helper.Contains("GetForegroundWindow", StringComparison.Ordinal) &&
              runtimeController.Contains("CoreServiceClient.TryEvaluateRuntime(input, out var remotePlan)", StringComparison.Ordinal) &&
              runtimeController.Contains("RuntimePolicy.Evaluate(input)", StringComparison.Ordinal) &&
              runtimeController.Contains("EfficiencyEnabled: settings.EfficiencyMode", StringComparison.Ordinal) &&
              runtimeController.Contains("ProcessPowerService.SetBackgroundMode(plan.BackgroundThrottle);", StringComparison.Ordinal) &&
              runtimeController.Contains("new UiPeriodicTimer(TimeSpan.FromMilliseconds(TelemetryCadence.EfficiencyTickMs), Tick)", StringComparison.Ordinal) &&
              runtimeController.Contains("new UiOneShot(TimeSpan.FromMilliseconds(TelemetryCadence.StartupTrimDelayMs),", StringComparison.Ordinal) &&
              runtimeController.Contains("new UiOneShot(TimeSpan.FromMilliseconds(TelemetryCadence.WorkingSetTrimDelayMs),", StringComparison.Ordinal) &&
              runtimeController.Contains("TrimWorkingSetAsync()", StringComparison.Ordinal) &&
              runtimeController.Contains("public void TrimBackgroundNow()", StringComparison.Ordinal) &&
              efficiencyApp.Contains("_runtime?.TrimBackgroundNow();", StringComparison.Ordinal) &&
              runtimePolicy.Contains("public static bool ShouldThrottle(", StringComparison.Ordinal) &&
              runtimePolicy.Contains("public static bool ShouldTrimIdle(", StringComparison.Ordinal) &&
              runtimePolicy.Contains("public static RuntimePolicyPlan Evaluate(", StringComparison.Ordinal) &&
              !processPower.Contains("ShouldTrimIdle(") &&
              Read("ClevoOpenControl.Core", "Models", "AppSettings.cs").Contains("public bool EfficiencyMode", StringComparison.Ordinal) &&
              efficiencySettings.Contains("x:Name=\"EfficiencyModeToggle\"", StringComparison.Ordinal) &&
              efficiencySettingsCode.Contains("EfficiencyModeToggle_Click", StringComparison.Ordinal) &&
              efficiencySettingsCode.Contains("EfficiencyModeToggle.IsOn = s.EfficiencyMode;", StringComparison.Ordinal) &&
              processPower.Contains("blocking: false, compacting: false", StringComparison.Ordinal) &&
              !processPower.Contains("blocking: true", StringComparison.Ordinal) &&
              !efficiencyApp.Contains("window.Activated += (_, _) => UpdateTelemetryActivity();", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "MainWindow.xaml.cs").Contains("AppServices.Runtime is { } runtime") &&
              Read("ClevoOpenControl", "MainWindow.xaml.cs").Contains("runtime.RestoreForeground()"),
            "Efficiency mode must be configurable by default, throttle only when COC is hidden/minimized, keep fan work unthrottled and trim memory without a blocking compacting GC.");
        string lhmSource = Read("ClevoOpenControl.Core", "Services", "Hardware", "LhmSensorService.cs");
        string telemetrySource = Read("ClevoOpenControl.Core", "Services", "Hardware", "TelemetryService.cs");
        Check(lhmSource.Contains("public LhmSnapshot? GetLatestSnapshot(LhmSensorGroups groups)", StringComparison.Ordinal) &&
              lhmSource.Contains("StartBackgroundSampleLocked(groups, now)", StringComparison.Ordinal) &&
              lhmSource.Contains("SampleWatchdogMs", StringComparison.Ordinal) &&
              telemetrySource.Contains("var lhm = _lhm.GetLatestSnapshot(groups);", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "SettingsService.cs")
                  .Contains("if (!efficiencyPresent) loaded.EfficiencyMode = true;", StringComparison.Ordinal),
            "LibreHardwareMonitor sampling must run in the background with only missing sensor groups and a watchdog so it cannot freeze telemetry.");

        string fanTelemetry = Read("ClevoOpenControl.Core", "Services", "Hardware", "TelemetryService.cs");
        string dashboardFan = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs");
        string coolingFan = Read("ClevoOpenControl.Views", "Pages", "CoolingPage.xaml.cs");
        string nvidiaSource = Read("ClevoOpenControl.Core", "Services", "Hardware", "OsHardwareProvider.Gpu.cs");
        string cadence = Read("ClevoOpenControl.Core", "Services", "Hardware", "TelemetryCadence.cs");
        string coolingSource = Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareService.Cooling.cs");
        string trayStatusSource = Read("ClevoOpenControl.UI", "Services", "TrayStatusService.cs");
        Check(!fanTelemetry.Contains("_nextFanPollMs", StringComparison.Ordinal) &&
              fanTelemetry.Contains("snap.FanChannels.Add(new FanChannelTelemetry", StringComparison.Ordinal) &&
              fanTelemetry.Contains("if (sleeping && slot is 1 or 2) continue;", StringComparison.Ordinal) &&
              dashboardFan.Contains("s.FanChannels.FirstOrDefault(c => c.Slot == slot)", StringComparison.Ordinal) &&
              coolingFan.Contains("snapshot?.FanChannels", StringComparison.Ordinal) &&
              !coolingFan.Contains("_layout.ManualMask & sample.ReportedMask", StringComparison.Ordinal) &&
              nvidiaSource.Contains("usedNvml ? TelemetryCadence.NvmlMs : TelemetryCadence.NvidiaSmiMs", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "GpuPerfCounterSampler.cs")
                  .Contains("TelemetryCadence.GpuCounterMs", StringComparison.Ordinal) &&
              coolingSource.Contains("TelemetryCadence.FanSampleMs", StringComparison.Ordinal) &&
              coolingSource.Contains("fresh: true", StringComparison.Ordinal) &&
              trayStatusSource.Contains("if (_foreground == snapshot.IsBackground) return;", StringComparison.Ordinal) &&
              trayStatusSource.Contains("_telemetry.BackgroundPolling = enabled;", StringComparison.Ordinal) &&
              !trayStatusSource.Contains("new System.Threading.Timer", StringComparison.Ordinal) &&
              fanTelemetry.Contains("public bool BackgroundPolling", StringComparison.Ordinal) &&
              fanTelemetry.Contains("PollBackgroundOnceAsync", StringComparison.Ordinal) &&
              !fanTelemetry.Contains("ReadTraySnapshot", StringComparison.Ordinal) &&
              cadence.Contains("TrayIntervalMs = 5_000", StringComparison.Ordinal) &&
              cadence.Contains("NvmlMs = 900", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "MainWindow.xaml.cs").Contains("if (snapshot.IsBackground) return;", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "MainWindow.xaml.cs").Contains("_powerPage?.UpdateTelemetry(snapshot);", StringComparison.Ordinal) &&
              !Read("ClevoOpenControl.Views", "Pages", "PowerPage.xaml.cs").Contains("_livePowerTimer", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs")
                  .Contains("TelemetryCadence.SystemStatePollMs", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "TrendHistoryService.cs")
                  .Contains("=> AddSnapshot(snapshot);", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "TrendHistoryService.cs")
                  .Contains("TrendHistoryRules.BackgroundSampleDue", StringComparison.Ordinal),
            "Fan/telemetry channels must share cached fast samples, publish tray snapshots through one stream, and keep slow page reads off realtime timers.");
        foreach (string language in new[] { "en", "zh-Hans", "zh-Hant" })
            Check(Read("ClevoOpenControl", "Assets", "Lang", language + ".json").Contains("\"Overview.ShortFan4\"", StringComparison.Ordinal),
                $"{language} must label the fourth fan consistently on the dashboard.");

        string installConfig = Read("installer", "fluentsetup.json");
        Check(installConfig.Contains("\"removeFiles\"", StringComparison.Ordinal) &&
              installConfig.Contains("\".coc-logon-choice\"", StringComparison.Ordinal) &&
              installConfig.Contains("{InstallDir}\\\\.coc-install-id", StringComparison.Ordinal) &&
              installConfig.Contains("{InstallDir}\\\\.coc-logon-choice", StringComparison.Ordinal),
            "Installer must clean the temporary logon marker and remove installation markers on uninstall.");
    }

    private static void IconSvgSupport()
    {
        string vector = Read("ClevoOpenControl.UI", "Controls", "VectorIcon.cs");
        string vectorData = Read("ClevoOpenControl.UI", "Controls", "VectorIconData.cs");
        string appProject = Read("ClevoOpenControl", "ClevoOpenControl.csproj");
        string setupProject = Read("ClevoOpenControl.SetupHelper", "ClevoOpenControl.SetupHelper.csproj");
        Check(vector.Contains("using Microsoft.UI.Xaml.Media.Imaging;", StringComparison.Ordinal) &&
              vector.Contains("SvgSourceProperty", StringComparison.Ordinal) &&
              vector.Contains("new SvgImageSource()", StringComparison.Ordinal) &&
              vector.Contains("svg.OpenFailed += OnSvgOpenFailed;", StringComparison.Ordinal) &&
              vector.Contains("svg.UriSource = uri;", StringComparison.Ordinal) &&
              vector.Contains("_svgImage.Source = svg;", StringComparison.Ordinal) &&
              vector.Contains("_svgImage.Source = null;", StringComparison.Ordinal) &&
              vector.Contains("ResolveSvgUri", StringComparison.Ordinal) &&
              vector.Contains("Visibility.Collapsed", StringComparison.Ordinal) &&
              vector.Contains("glyph.IsSvg", StringComparison.Ordinal) &&
              vectorData.Contains("string? SvgSource = null", StringComparison.Ordinal) &&
              vectorData.Contains("internal static IconGlyph Svg(string source)", StringComparison.Ordinal) &&
              vectorData.Contains("internal bool IsSvg", StringComparison.Ordinal),
            "Colored SVG icons must use Microsoft's SvgImageSource path with OpenFailed handling, foreground isolation and a path-glyph fallback.");
        Check(appProject.Contains("..\\ClevoOpenControl.UI\\Assets\\Icons\\*.svg", StringComparison.Ordinal) &&
              appProject.Contains("Link=\"Assets\\Icons\\%(Filename)%(Extension)\"", StringComparison.Ordinal) &&
              setupProject.Contains("..\\ClevoOpenControl.UI\\Assets\\Icons\\*.svg", StringComparison.Ordinal) &&
              setupProject.Contains("Link=\"Assets\\Icons\\%(Filename)%(Extension)\"", StringComparison.Ordinal),
            "SVG icon assets must ship with both the main app and Setup Helper payloads.");
    }

    private static void IconAssetsUseFluentOutlines()
    {
        string vector = Read("ClevoOpenControl.UI", "Controls", "VectorIcon.cs");
        string vectorData = Read("ClevoOpenControl.UI", "Controls", "VectorIconData.cs");
        string parser = Read("ClevoOpenControl.UI", "Controls", "IconPathParser.cs");
        string layout = Read("ClevoOpenControl.UI", "Controls", "IconLayout.cs");
        string cardHeader = Read("ClevoOpenControl.UI", "Controls", "CardHeaderControl.cs");
        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        string mainXaml = Read("ClevoOpenControl", "MainWindow.xaml");
        string mainCode = Read("ClevoOpenControl", "MainWindow.xaml.cs");
        string tray = Read("ClevoOpenControl.UI", "Controls", "TrayMenuContent.xaml.cs");
        string setupXaml = Read("ClevoOpenControl.SetupHelper", "SetupWindow.xaml");
        string setupCode = Read("ClevoOpenControl.SetupHelper", "SetupWindow.xaml.cs");
        string settingsXaml = Read("ClevoOpenControl.Views", "Pages", "SettingsPage.xaml");
        string osd = Read("ClevoOpenControl.UI", "Services", "OsdService.cs");
        string themes = Read("ClevoOpenControl.UI", "Controls", "ThemeResources.cs");
        Check(parser.Contains("FillRule.Nonzero", StringComparison.Ordinal) &&
              parser.Contains("PathGeometry", StringComparison.Ordinal) &&
              parser.Contains("GeometryGroup", StringComparison.Ordinal) &&
              vector.Contains("IconPathParser.Parse(glyphInfo.Data, nonzero: glyphInfo.Filled)", StringComparison.Ordinal) &&
              vector.Contains("Viewbox", StringComparison.Ordinal) &&
              vector.Contains("_path.Width = _canvas.Width = size;", StringComparison.Ordinal) &&
              !FileExists("ClevoOpenControl.UI", "Controls", "FluentIcon.cs") &&
              !FileExists("ClevoOpenControl.UI", "Controls", "FluentIconData.cs"),
            "Every icon must render through the single VectorIcon artboard with the SVG nonzero fill rule; no second icon control may exist.");
        Check(CountIn(vectorData, "IconGlyph.Fill(\"") == 93 && CountIn(vectorData, "IconGlyph.Stroke(\"") == 3,
            "The unified icon table must hold 93 fill glyphs and 3 retained stroke glyphs.");
        foreach (string kind in new[] { "Gpu", "Fan", "Wind" })
            Check(vectorData.Contains($"VectorIconKind.{kind} => IconGlyph.Stroke(", StringComparison.Ordinal),
                $"VectorIcon.{kind} must keep its stroke glyph because Fluent has no matching shape.");
        Check(vector.Contains("_path.StrokeThickness = 1.5;", StringComparison.Ordinal) &&
              vector.Contains("Filled ? 0 : 0.75;", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Gpu => IconGlyph.Stroke(\"M 3 16.5 H 19.2", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Fan => IconGlyph.Stroke(\"M 10.944 15.941 A 5.474", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Wind => IconGlyph.Stroke(\"M 12.72 18.84 A 1.8", StringComparison.Ordinal),
            "Retained Lucide stroke glyphs must use the 0.9-scaled 24-unit geometry and a 1.5-unit pen to match Fluent 24 regular ink size and weight.");
        Check(vectorData.Contains("VectorIconKind.Cpu => IconGlyph.Fill(\"M 10 7 A 3 3 0 1 0 10 13", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Board => IconGlyph.Fill(\"M 3 6 A 3 3 0 0 1 6 3", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Waves => IconGlyph.Fill(\"M 15 4 A 0.5 0.5 0 0 1 15.468 4.324", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Blend => IconGlyph.Fill(\"M 7.5 3 A 4.5 4.5 0 0 0 7 11.973", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Palette => IconGlyph.Fill(\"M 10 2 A 8 8 0 0 1 13.388 17.249", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Route => IconGlyph.Fill(\"M 7.25 2 C 7.88 2 8.353 2.373", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.BookCheck => IconGlyph.Fill(\"M 10 16 C 9.544 16.607 8.818 17 8 17", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Touchpad => IconGlyph.Fill(\"M 8.5 12 A 0.5 0.5 0 0 0 8.5 13", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Slash => IconGlyph.Fill(\"M 18 10 A 8 8 0 1 1 2 10", StringComparison.Ordinal),
            "Requested icon replacements must use the official Fluent UI System Icons paths.");
        Check(vectorData.Contains("VectorIconKind.Memory => IconGlyph.Fill(\"M 14.414 4.586 A 2 2 0 0 0 13 4", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Display => IconGlyph.Fill(\"M 4 2 A 2 2 0 0 0 2 4", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Osd => IconGlyph.Fill(\"M 17 5.5 A 2.5 2.5 0 0 0 14.5 3", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.License => IconGlyph.Fill(\"M 1 4 A 2 2 0 0 1 3 2", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.MonitorCog => IconGlyph.Fill(\"M 6 3 A 3 3 0 0 0 3 6", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Scan => IconGlyph.Fill(\"M 3.5 2 A 1.5 1.5 0 0 0 2 3.5", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.NavHome => IconGlyph.Fill(\"M 8.998 2.388 A 1.5 1.5 0 0 1 11.003 2.388", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.NavPower => IconGlyph.Fill(\"M 6.19 2.77", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.ModeQuiet => IconGlyph.Fill(\"M 15.493 13.497", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.TrayShow => IconGlyph.Fill(\"M 6 3 A 3 3 0 0 0 3 6", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.PulseSquare => IconGlyph.Fill(\"M 14 3 A 3 3 0 0 1 17 6", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Color => IconGlyph.Fill(\"M 10 2 A 8 8 0 0 1 13.388 17.249", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Airplane => IconGlyph.Fill(\"M 8.782 8.29 L 8.097 2.806", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Camera => IconGlyph.Fill(\"M 10 6 A 4 4 0 1 0 10 14", StringComparison.Ordinal) &&
              vectorData.Contains("VectorIconKind.Unlock => IconGlyph.Fill(\"M 15 1 A 4 4 0 0 1 19 5", StringComparison.Ordinal),
            "Sidebar, tray, card and OSD glyphs must use the official Fluent UI System Icons Regular paths.");
        // WinUI's Path markup parser misplaces subpaths that start with a relative "m" after "z".
        // Every glyph path is therefore stored pre-normalized as absolute, space-separated commands.
        var glyphPaths = System.Text.RegularExpressions.Regex.Matches(vectorData, @"IconGlyph\.(?:Fill|Stroke)\(""([^""]*)""")
            .Select(match => match.Groups[1].Value).ToArray();
        Check(glyphPaths.Length == 96 &&
              glyphPaths.All(path => !System.Text.RegularExpressions.Regex.IsMatch(path, "[a-z]")) &&
              glyphPaths.All(path => System.Text.RegularExpressions.Regex.IsMatch(path, "^M [0-9A-Za-z .,-]+$")) &&
              glyphPaths.All(path => System.Text.RegularExpressions.Regex.IsMatch(path, "^[MmLlHhVvCcSsQqTtAaZz0-9 .,-]+$")),
            "Icon paths must contain only absolute uppercase commands with explicit separators so WinUI renders every subpath at the correct position.");
        static string[] EnumNames(string source, string declaration)
        {
            int start = source.IndexOf(declaration, StringComparison.Ordinal);
            Check(start >= 0, $"Missing enum {declaration}.");
            int open = source.IndexOf('{', start), close = source.IndexOf('}', open);
            return source[(open + 1)..close]
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(entry => entry.Split('=')[0].Trim()).Where(name => name != "None").ToArray();
        }
        string[] vectorKinds = EnumNames(vector, "public enum VectorIconKind");
        Check(vectorKinds.Length == 96 && vectorKinds.All(k => vectorData.Contains($"VectorIconKind.{k} => IconGlyph.", StringComparison.Ordinal)),
            "Every VectorIconKind needs a glyph entry.");
        Check(!mainXaml.Contains("FluentIcon", StringComparison.Ordinal) &&
              !mainCode.Contains("FluentIcon", StringComparison.Ordinal) &&
              mainCode.Contains("ThemeIcon.Kind = pref switch", StringComparison.Ordinal) &&
              mainCode.Contains("child is VectorIcon icon", StringComparison.Ordinal) &&
              tray.Contains("VectorIconKind.ModePerformance", StringComparison.Ordinal) &&
              tray.Contains("VectorIconKind.Check", StringComparison.Ordinal) &&
              !tray.Contains("FontIcon", StringComparison.Ordinal) &&
              setupXaml.Contains("<controls:VectorIcon x:Name=\"ComponentGlyph\"", StringComparison.Ordinal) &&
              !setupXaml.Contains("IconFontFamily", StringComparison.Ordinal) &&
              setupCode.Contains("glyph.Kind = ok switch", StringComparison.Ordinal) &&
              osd.Contains("public static class OsdGlyphs", StringComparison.Ordinal) &&
              osd.Contains("public const VectorIconKind PowerMode = VectorIconKind.Power;", StringComparison.Ordinal) &&
              osd.Contains("public const VectorIconKind FanMode = VectorIconKind.PulseSquare;", StringComparison.Ordinal) &&
              osd.Contains("Kind = VectorIconKind.Slash", StringComparison.Ordinal) &&
              !shared.Contains("IconFontFamily", StringComparison.Ordinal) &&
              !themes.Contains("IconFont", StringComparison.Ordinal),
            "All app icons must render through VectorIcon; title bar, tray, setup helper and OSD must not depend on icon fonts.");
        string cardTitleStyle = Block(shared, "<Style x:Key=\"CardTitleIconStyle\"");
        string buttonIconStyle = Block(shared, "<Style x:Key=\"ButtonIconStyle\"");
        Check(cardTitleStyle.Contains("Value=\"0,0,8,0\"", StringComparison.Ordinal) &&
              buttonIconStyle.Contains("Value=\"0,0,6,0\"", StringComparison.Ordinal) &&
              layout.Contains("TitleTopMargin = 0;", StringComparison.Ordinal) &&
              layout.Contains("InlineTopMargin = 0;", StringComparison.Ordinal) &&
              cardHeader.Contains("Margin = IconLayout.TitleIconMargin", StringComparison.Ordinal) &&
              cardHeader.Contains("OpticalText.SetCenter(_title, true)", StringComparison.Ordinal) &&
              !cardHeader.Contains("TranslateTransform", StringComparison.Ordinal) &&
              !settingsXaml.Contains("Margin=\"0,1.5,8,0\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "SettingsPage.xaml.cs")
                  .Contains("ComponentsStatusGlyph.Margin = IconLayout.TopAlignedIconMargin;", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "LightingPage.xaml.cs")
                  .Contains("Margin = IconLayout.InlineIconMargin()", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "SettingsPage.xaml.cs")
                  .Contains("Margin = IconLayout.InlineIconMargin()", StringComparison.Ordinal),
            "Icon + text rows must keep icons on the centred line box and lift Source Han Sans text to the same optical centre line.");
        OpticalAlignmentContracts();
        Check(!Read("ClevoOpenControl.Views", "Pages", "AboutPage.xaml").Contains("Margin=\"0,0,6,0\"", StringComparison.Ordinal),
            "Button icons must inherit their inline margin from ButtonIconStyle instead of repeating it on every call site.");
    }

    /// <summary>
    /// Verifies optical text centring is derived from the bundled font's vertical metrics
    /// through one attached helper instead of fixed per-control offsets or asymmetric
    /// padding, while card headers still share equal row heights across columns.
    /// </summary>
    private static void OpticalAlignmentContracts()
    {
        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        string section = Block(shared, "<Style x:Key=\"SectionTitleStyle\"");
        string subsection = Block(shared, "<Style x:Key=\"SubSectionTitleStyle\"");
        string cardTitle = Block(shared, "<Style x:Key=\"CardTitleIconStyle\"");
        string buttonIcon = Block(shared, "<Style x:Key=\"ButtonIconStyle\"");
        string legendDot = Block(shared, "<Style x:Key=\"LegendDotStyle\"");
        string legendLine = Block(shared, "<Style x:Key=\"LegendLineStyle\"");
        string appButton = Block(shared, "<Style x:Key=\"AppButtonStyle\"");
        string dialogButton = Block(shared, "<Style x:Key=\"DialogButtonStyle\"");
        string optical = Read("ClevoOpenControl.UI", "Controls", "OpticalText.cs");
        string uiFont = Read("ClevoOpenControl.UI", "Controls", "UiFontService.cs");
        string metrics = Read("ClevoOpenControl.Core", "Services", "FontOpticalMetrics.cs");
        Check(section.Contains("<Setter Property=\"controls:OpticalText.Center\" Value=\"True\" />", StringComparison.Ordinal) &&
              subsection.Contains("<Setter Property=\"controls:OpticalText.Center\" Value=\"True\" />", StringComparison.Ordinal) &&
              !section.Contains("TranslateTransform", StringComparison.Ordinal) &&
              !subsection.Contains("TranslateTransform", StringComparison.Ordinal) &&
              cardTitle.Contains("Value=\"0,0,8,0\"", StringComparison.Ordinal) &&
              buttonIcon.Contains("Value=\"0,0,6,0\"", StringComparison.Ordinal) &&
              legendDot.Contains("Value=\"0,0,8,0\"", StringComparison.Ordinal) &&
              legendLine.Contains("Value=\"0,0,6,0\"", StringComparison.Ordinal) &&
              !dialogButton.Contains("Padding", StringComparison.Ordinal) &&
              appButton.Contains("controls:OpticalText.Center=\"True\"", StringComparison.Ordinal) &&
              !appButton.Contains("Margin=\"0,0,0,2.25\"", StringComparison.Ordinal) &&
              !appButton.Contains("<ContentPresenter.RenderTransform>", StringComparison.Ordinal) &&
              !shared.Contains("0,2.5,8,0", StringComparison.Ordinal) &&
              !shared.Contains("0,2,6,0", StringComparison.Ordinal),
            "Shared heading, dialog and button styles must use the font-metric optical helper instead of fixed per-control offsets or asymmetric padding.");

        Check(optical.Contains("public static class OpticalText", StringComparison.Ordinal) &&
              optical.Contains("GetCenter", StringComparison.Ordinal) &&
              optical.Contains("UiFontService.OpticalOffsetDip(fontSize)", StringComparison.Ordinal) &&
              optical.Contains("RegisterPropertyChangedCallback(TextBlock.FontSizeProperty", StringComparison.Ordinal) &&
              optical.Contains("ConditionalWeakTable<FrameworkElement, TranslateTransform>", StringComparison.Ordinal) &&
              optical.Contains("element.RenderTransform = translate;", StringComparison.Ordinal) &&
              !optical.Contains("element.RenderTransform is null") &&
              uiFont.Contains("FontOpticalMetrics.OffsetEm(m) * fontSize", StringComparison.Ordinal) &&
              uiFont.Contains("FontOpticalMetrics.InkCenterAboveBaselineEm(m)", StringComparison.Ordinal) &&
              uiFont.Contains("FontOpticalMetrics.ReadFile(", StringComparison.Ordinal) &&
              uiFont.Contains("OpticalText.Refresh(root);", StringComparison.Ordinal) &&
              metrics.Contains("public static double InkCenterAboveBaselineEm(FontVerticalMetrics metrics)", StringComparison.Ordinal) &&
              metrics.Contains("CapHeight / 2.0 + metrics.XHeight / 2.0 + emCenter", StringComparison.Ordinal) &&
              metrics.Contains("tables.TryGetValue(\"head\"", StringComparison.Ordinal) &&
              metrics.Contains("tables.TryGetValue(\"hhea\"", StringComparison.Ordinal) &&
              metrics.Contains("tables.TryGetValue(\"OS/2\"", StringComparison.Ordinal) &&
              metrics.Contains("stream.Position = os2.Offset + 86;", StringComparison.Ordinal),
            "Optical text centring must be derived from the bundled font's head/hhea/OS/2 metrics (cap height, x-height, em box) and must track its own TranslateTransform, since WinUI returns an identity MatrixTransform before one is assigned.");

        var cn = ClevoOpenControl.Services.FontOpticalMetrics.ReadFile(
            Path.Combine(Root, "ClevoOpenControl.UI", "Assets", "Fonts", "SourceHanSansCN-VF.ttf"));
        var tw = ClevoOpenControl.Services.FontOpticalMetrics.ReadFile(
            Path.Combine(Root, "ClevoOpenControl.UI", "Assets", "Fonts", "SourceHanSansTW-VF.ttf"));
        Check(cn == new ClevoOpenControl.Services.FontVerticalMetrics(1160, -288, 880, -120, 733, 543, 1000) &&
              tw == new ClevoOpenControl.Services.FontVerticalMetrics(1160, -288, 880, -120, 733, 543, 1000) &&
              Math.Abs(ClevoOpenControl.Services.FontOpticalMetrics.OffsetEm(cn.Value) - (436.0 - (733.0 / 2 + 543.0 / 2 + 380.0) / 3) / 1000.0) < 1e-9 &&
              Math.Abs(ClevoOpenControl.Services.FontOpticalMetrics.OffsetEm(cn.Value) - 0.0966666667) < 1e-8 &&
              Math.Abs(ClevoOpenControl.Services.FontOpticalMetrics.OffsetEm(1000, -300, 800, -200, 700, 500, 1000) - 0.05) < 1e-9 &&
              Math.Abs(ClevoOpenControl.Services.FontOpticalMetrics.OffsetEm(1000, -200, 800, -100, 0, 0, 1000) - 0.05) < 1e-9 &&
              ClevoOpenControl.Services.FontOpticalMetrics.OffsetEm(1000, -200, 800, -100, 700, 500, 0) == 0,
            "Bundled font tables and the optical offset formula must match the expected Source Han Sans metrics.");

        string mainWindow = Read("ClevoOpenControl", "MainWindow.xaml");
        string dashboardPill = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml");
        Check(mainWindow.Contains("x:Name=\"ModelPill\" Padding=\"10,3\"", StringComparison.Ordinal) &&
              mainWindow.Contains("x:Name=\"ModelText\"", StringComparison.Ordinal) &&
              CountIn(mainWindow, "controls:OpticalText.Center=\"True\"") == 4 &&
              !mainWindow.Contains("TranslateTransform", StringComparison.Ordinal) &&
              dashboardPill.Contains("x:Name=\"DisplayModelPill\" Grid.Column=\"1\" Padding=\"8,3\"", StringComparison.Ordinal) &&
              dashboardPill.Contains("x:Name=\"DisplayModelText\"", StringComparison.Ordinal) &&
              !dashboardPill.Contains("1.5,8,4.5", StringComparison.Ordinal),
            "Title bar text, the model pill and the display model pill must use the metric optical helper with symmetric padding.");

        string layout = Read("ClevoOpenControl.UI", "Controls", "IconLayout.cs");
        Check(layout.Contains("TitleTopMargin = 0;", StringComparison.Ordinal) &&
              layout.Contains("InlineTopMargin = 0;", StringComparison.Ordinal) &&
              !layout.Contains("TopAlignedTopMargin", StringComparison.Ordinal) &&
              layout.Contains("TopAlignedIconMarginFor(16, 13)", StringComparison.Ordinal) &&
              layout.Contains("UiFontService.TextInkCenterFromLineTop(fontSize)", StringComparison.Ordinal) &&
              uiFont.Contains("TextInkCenterFromLineTop", StringComparison.Ordinal),
            "IconLayout constants must match the shared XAML styles and derive top-aligned status icon offsets from font metrics without stale zero-offset constants.");

        string dashboard = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml");
        Check(dashboard.Contains("MinHeight=\"{StaticResource CardHeaderHeight}\" VerticalAlignment=\"Center\">\n                            <controls:VectorIcon Style=\"{StaticResource CardTitleIconStyle}\" Kind=\"Cpu\"", StringComparison.Ordinal) &&
              dashboard.Contains("<Grid Margin=\"0,0,0,8\" MinHeight=\"{StaticResource CardHeaderHeight}\">", StringComparison.Ordinal) &&
              dashboard.Contains("MinHeight=\"{StaticResource CardHeaderHeight}\" VerticalAlignment=\"Center\">\n                                <controls:VectorIcon Style=\"{StaticResource CardTitleIconStyle}\" Kind=\"GpuSwitch\"", StringComparison.Ordinal) &&
              dashboard.Contains("MinHeight=\"{StaticResource CardHeaderHeight}\" VerticalAlignment=\"Center\">\n                                        <controls:VectorIcon Style=\"{StaticResource CardTitleIconStyle}\" Kind=\"Switches\"", StringComparison.Ordinal) &&
              CountIn(dashboard, "MinHeight=\"{StaticResource MetricRowHeight}\"") >= 20 &&
              !dashboard.Contains("MinHeight=\"22\"", StringComparison.Ordinal) &&
              !dashboard.Contains("MinHeight=\"24\"", StringComparison.Ordinal),
            "Dashboard card headers and metric rows must use the shared row-height tokens so titles line up across columns without per-card magic heights.");

        string power = Read("ClevoOpenControl.Views", "Pages", "PowerPage.xaml");
        Check(power.Contains("MinHeight=\"{StaticResource ControlHeight}\" VerticalAlignment=\"Center\">\n                                    <controls:VectorIcon Style=\"{StaticResource CardTitleIconStyle}\" Kind=\"ChartLine\"", StringComparison.Ordinal) &&
              power.Contains("<Grid Margin=\"0,0,0,8\" MinHeight=\"{StaticResource ControlHeight}\">", StringComparison.Ordinal) &&
              power.Contains("MinHeight=\"{StaticResource ControlHeight}\" VerticalAlignment=\"Center\">\n                                <controls:VectorIcon Style=\"{StaticResource CardTitleIconStyle}\" Kind=\"Window\"", StringComparison.Ordinal),
            "Power card header rows must use the control height so stacked and side-by-side titles align.");

        string lighting = Read("ClevoOpenControl.Views", "Pages", "LightingPage.xaml");
        Check(lighting.Contains("<Grid Margin=\"0,0,0,8\" MinHeight=\"{StaticResource CardHeaderHeight}\">", StringComparison.Ordinal) &&
              lighting.Contains("VerticalAlignment=\"Center\">\n                                    <controls:VectorIcon Style=\"{StaticResource CardTitleIconStyle}\" Kind=\"Keyboard\"", StringComparison.Ordinal) &&
              CountIn(lighting, "MinHeight=\"{StaticResource CardHeaderHeight}\"") == 4 &&
              !lighting.Contains("MinHeight=\"24\"", StringComparison.Ordinal),
            "Lighting card header rows must share the CardHeaderHeight title row token.");
        string temperature = Read("ClevoOpenControl.Views", "Pages", "TemperaturePage.xaml.cs");
        string dashboardCode = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs");
        Check(power.Contains("MinHeight=\"{StaticResource MetricRowHeight}\"", StringComparison.Ordinal) &&
              !power.Contains("MinHeight=\"22\"", StringComparison.Ordinal) &&
              temperature.Contains("MinHeight = UiLayout.MetricRowHeight", StringComparison.Ordinal) &&
              dashboardCode.Contains("new Thickness(0, 0, 0, UiLayout.CardGap)", StringComparison.Ordinal) &&
              !dashboardCode.Contains("new Thickness(0, 0, 0, 12)", StringComparison.Ordinal),
            "Power and temperature rows must use the MetricRowHeight token and responsive dashboard card gaps must reuse UiLayout.CardGap.");

        string setup = Read("ClevoOpenControl.SetupHelper", "SetupWindow.xaml");
        Check(CountIn(setup, "controls:OpticalText.Center=\"True\"") == 8 &&
              !setup.Contains("TranslateTransform", StringComparison.Ordinal) &&
              CountIn(setup, "Margin=\"0\" VerticalAlignment=\"Center\"") == 3,
            "Setup Helper rows must use the metric optical helper for titles and status text while keeping icons on the row centre line.");
    }

    private static void BundledFontContracts()
    {
        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        Check(shared.Contains("<FontFamily x:Key=\"AppFontFamily\">ms-appx:///Assets/Fonts/SourceHanSansCN-VF.ttf#Source Han Sans CN VF, ms-appx:///Assets/Fonts/SourceHanSansTW-VF.ttf#Source Han Sans TW VF, Microsoft YaHei UI, Segoe UI</FontFamily>", StringComparison.Ordinal) &&
              shared.Contains("<FontFamily x:Key=\"AppFontFamilyZhHant\">ms-appx:///Assets/Fonts/SourceHanSansTW-VF.ttf#Source Han Sans TW VF, ms-appx:///Assets/Fonts/SourceHanSansCN-VF.ttf#Source Han Sans CN VF", StringComparison.Ordinal),
            "AppFontFamily must stack Source Han Sans CN/TW with system fallbacks, and AppFontFamilyZhHant must put TW first.");

        var fontHashes = new Dictionary<string, string>
        {
            ["SourceHanSansCN-VF.ttf"] = "25A01E41B5CC99893EB35A6CD2CC7611841DC19EB03CBAF7F0C1DE8210F2BA0B",
            ["SourceHanSansTW-VF.ttf"] = "CF6889F4C0F1ADEAF814CA3E98CC692D9E2D706501CF7545B9B58F6E3966B6AC",
        };
        foreach (var (name, hash) in fontHashes)
        {
            string path = Path.Combine(Root, "ClevoOpenControl.UI", "Assets", "Fonts", name);
            Check(File.Exists(path) &&
                  Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))) == hash,
                $"The bundled {name} font must be present and byte-identical to the unmodified upstream file.");
        }
        string license = Read("ClevoOpenControl.UI", "Assets", "Fonts", "SourceHanSans_LICENSE.txt");
        Check(license.Contains("Copyright 2014-2025 Adobe", StringComparison.Ordinal) &&
              license.Contains("Reserved Font", StringComparison.Ordinal) &&
              license.Contains("'Source'", StringComparison.Ordinal) &&
              license.Contains("SIL OPEN FONT LICENSE Version 1.1", StringComparison.Ordinal),
            "The Source Han Sans license text must be retained beside the bundled fonts.");

        foreach (var (dir, file) in new[]
                 {
                     ("ClevoOpenControl", "ClevoOpenControl.csproj"),
                     ("ClevoOpenControl.SetupHelper", "ClevoOpenControl.SetupHelper.csproj"),
                 })
        {
            string project = Read(dir, file);
            Check(project.Contains("..\\ClevoOpenControl.UI\\Assets\\Fonts\\*", StringComparison.Ordinal) &&
                  project.Contains("Link=\"Assets\\Fonts\\%(Filename)%(Extension)\"", StringComparison.Ordinal) &&
                  project.Contains("CopyToPublishDirectory=\"PreserveNewest\"", StringComparison.Ordinal),
                $"{file} must copy the bundled font and license into the app payload.");
        }

        string notice = Read("NOTICE.md");
        Check(notice.Contains("Source Han Sans", StringComparison.Ordinal) &&
              notice.Contains("SourceHanSansCN-VF.ttf", StringComparison.Ordinal) &&
              notice.Contains("SourceHanSansTW-VF.ttf", StringComparison.Ordinal) &&
              notice.Contains("2014–2025 Adobe", StringComparison.Ordinal) &&
              notice.Contains("SIL Open Font License 1.1", StringComparison.Ordinal) &&
              !notice.Contains("HarmonyOS", StringComparison.Ordinal),
            "NOTICE.md must attribute the bundled Source Han Sans fonts and retain no HarmonyOS notice.");

        string uiFont = Read("ClevoOpenControl.UI", "Controls", "UiFontService.cs");
        Check(uiFont.Contains("\"zh-Hant\"", StringComparison.Ordinal) &&
              uiFont.Contains("IsUiFontFamily", StringComparison.Ordinal) &&
              uiFont.Contains("LocalizeStyle", StringComparison.Ordinal) &&
              uiFont.Contains("LocalizationService.Instance.LanguageChanged", StringComparison.Ordinal),
            "UiFontService must select the TC-first family for zh-Hant and refresh existing and newly created text.");
        Check(Read("ClevoOpenControl.UI", "Controls", "WindowHelper.cs").Contains("UiFontService.EnsureInstalled();", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Controls", "ThemeResources.cs").Contains("UiFontService.LocalizeStyle(style)", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "App.xaml.cs").Contains("UiFontService.EnsureInstalled();", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.SetupHelper", "App.xaml.cs").Contains("UiFontService.EnsureInstalled();", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "MainWindow.xaml.cs").Contains("UiFontService.ApplyToWindow(this);", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "MainWindow.xaml.cs").Contains("UiFontService.ApplyToTree(page);", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Controls", "MarkdownRenderer.cs").Contains("ResolveFont() => UiFontService.Current;", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Controls", "TrendChart.cs").Contains("ResolveFontFamily() => UiFontService.Current;", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Services", "FluentDialog.cs").Contains("ApplyDialogFont(dialog);", StringComparison.Ordinal) &&
              Block(Read("ClevoOpenControl.UI", "Themes", "AppResources.xaml"), "<Style x:Key=\"NavLabelStyle\"").Contains("FontFamily", StringComparison.Ordinal),
            "The UI font stack must be applied to windows, pages, code-created text, dialogs and navigation labels.");

        string about = Read("ClevoOpenControl.Views", "Pages", "AboutPage.xaml");
        string aboutCode = Read("ClevoOpenControl.Views", "Pages", "AboutPage.xaml.cs");
        string openSourceCard = Block(about, "<Border x:Name=\"OpenSourceCard\"", "</Border>");
        Check(openSourceCard.Contains("x:Name=\"FontNoticeText\"", StringComparison.Ordinal) &&
              CountIn(about, "x:Name=\"FontNoticeText\"") == 1 &&
              aboutCode.Contains("FontNoticeText.Text = loc[\"About.FontNotice\"]", StringComparison.Ordinal),
            "The About page must display the Source Han Sans notice inside the open-source card only.");
        foreach (string language in new[] { "en", "zh-Hans", "zh-Hant" })
            Check(Read("ClevoOpenControl", "Assets", "Lang", language + ".json").Contains("\"About.FontNotice\":", StringComparison.Ordinal),
                $"{language}.json must localize the Source Han Sans notice.");

        string uiShared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        Check(Block(uiShared, "<Style x:Key=\"SectionTitleStyle\"").Contains("Value=\"Medium\"", StringComparison.Ordinal) &&
              Block(uiShared, "<Style x:Key=\"MetricValueStyle\"").Contains("Value=\"Medium\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Controls", "CardHeaderControl.cs").Contains("FontWeights.Medium", StringComparison.Ordinal) &&
              about.Contains("FontWeight=\"Medium\"", StringComparison.Ordinal) &&
              !about.Contains("SemiBold", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.SetupHelper", "SetupWindow.xaml").Contains("FontWeight=\"Medium\"", StringComparison.Ordinal),
            "Emphasized text must use the Medium weight rather than SemiBold so CJK stems stay cleaner at small sizes.");
    }

    private static void IconsAndTimersShareOnePipeline()
    {
        string scheduler = Read("ClevoOpenControl.UI", "Services", "UiScheduler.cs");
        Check(scheduler.Contains("public sealed class UiPeriodicTimer", StringComparison.Ordinal) &&
              scheduler.Contains("public sealed class UiOneShot", StringComparison.Ordinal) &&
              scheduler.Contains("public sealed class UiDebounce", StringComparison.Ordinal) &&
              scheduler.Contains("new DispatcherTimer", StringComparison.Ordinal),
            "All UI timers must route through the shared UiPeriodicTimer, UiOneShot and UiDebounce wrappers.");
        foreach (var (dir, file) in new[]
                 {
                     ("ClevoOpenControl", "App.xaml.cs"),
                     ("ClevoOpenControl.UI", "Services/AppRuntimeController.cs"),
                     ("ClevoOpenControl", "MainWindow.xaml.cs"),
                     ("ClevoOpenControl.Views", "Pages/DashboardPage.xaml.cs"),
                     ("ClevoOpenControl.Views", "Pages/LightingPage.xaml.cs"),
                     ("ClevoOpenControl.Views", "Windows/SystemInfoWindow.xaml.cs"),
                     ("ClevoOpenControl.Views", "Windows/DiscreteGpuWindow.xaml.cs"),
                     ("ClevoOpenControl.SetupHelper", "SetupWindow.xaml.cs"),
                     ("ClevoOpenControl.UI", "Controls/PreviewAnimation.cs"),
                     ("ClevoOpenControl.UI", "Services/OsdService.cs"),
                 })
        {
            string source = Read(dir, file);
            Check(!source.Contains("DispatcherTimer", StringComparison.Ordinal),
                $"{file} must not create or hold a raw DispatcherTimer.");
        }
        string dashboard = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs");
        Check(dashboard.Contains("new UiPeriodicTimer", StringComparison.Ordinal) &&
              dashboard.Contains("new UiDebounce", StringComparison.Ordinal) &&
              dashboard.Contains("TelemetryCadence.LockKeyPollMs", StringComparison.Ordinal) &&
              dashboard.Contains("TelemetryCadence.DeviceDebounceMs", StringComparison.Ordinal) &&
              dashboard.Contains("TelemetryCadence.GpuActivityPollMs", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "LightingPage.xaml.cs").Contains("new UiDebounce", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Windows", "SystemInfoWindow.xaml.cs").Contains("new UiOneShot", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.SetupHelper", "SetupWindow.xaml.cs").Contains("new UiOneShot", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "MainWindow.xaml.cs").Contains("new UiPeriodicTimer", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Services", "AppRuntimeController.cs").Contains("new UiPeriodicTimer", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Services", "AppRuntimeController.cs").Contains("new UiOneShot", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Windows", "DiscreteGpuWindow.xaml.cs").Contains("new UiPeriodicTimer", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Controls", "PreviewAnimation.cs").Contains("new UiPeriodicTimer", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Services", "OsdService.cs").Contains("new UiPeriodicTimer", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.UI", "Services", "OsdService.cs").Contains("new UiOneShot", StringComparison.Ordinal),
            "Pages, windows, OSD and previews must share the UI timer wrappers instead of reimplementing debounce/one-shot loops.");
        string cadence = Read("ClevoOpenControl.Core", "Services", "Hardware", "TelemetryCadence.cs");
        foreach (string name in new[]
                 {
                     "FanSchedulerIntervalMs", "CcShieldInitialDelayMs", "CcShieldIntervalMs", "UpdateCheckPollMs",
                     "CcWatchMs", "EfficiencyTickMs", "StartupTrimDelayMs", "LockKeyPollMs", "DeviceDebounceMs",
                     "GpuActivityPollMs", "KeyboardApplyDebounceMs", "LightBarApplyDebounceMs", "CopyResetMs",
                     "DiscreteGpuRefreshMs", "OsdFadeFrameMs", "PreviewFrameMs", "PreviewIdlePollMs",
                     "DisplayReconcileDelayMs", "LimitReasonsPollMs",
                     "AntiDustDurationMs", "DiscreteGpuSettleMs", "WorkingSetTrimDelayMs", "HotkeyAirplaneSettleMs",
                 })
        {
            Check(cadence.Contains($"public const int {name} = ", StringComparison.Ordinal),
                $"Shared cadence constant {name} is missing.");
        }
        Check(!Read("ClevoOpenControl.Core", "Services", "Hardware", "FanController.cs").Contains("const int SampleIntervalMs", StringComparison.Ordinal) &&
              !Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareService.Cooling.cs").Contains("const int AntiDustDurationMs", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "CcShieldGuard.cs").Contains("TelemetryCadence.CcShieldInitialDelayMs", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "UpdateCheckScheduler.cs").Contains("TelemetryCadence.UpdateCheckPollMs", StringComparison.Ordinal) &&
              Read("ClevoOpenControl", "MainWindow.xaml.cs").Contains("TelemetryCadence.DisplayReconcileDelayMs", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "PowerPage.xaml.cs").Contains("TelemetryCadence.LimitReasonsPollMs", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareService.Power.cs").Contains("TelemetryCadence.LimitReasonsPollMs", StringComparison.Ordinal),
            "Core timers must read their intervals from TelemetryCadence instead of keeping local magic numbers.");
        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        Check(shared.Contains("x:Key=\"AppDropDownButtonStyle\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "HardwareInfoPage.xaml").Contains("Margin=\"{StaticResource PagePadding}\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "HardwareInfoPage.xaml").Contains("Style=\"{StaticResource AppDropDownButtonStyle}\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "PowerPage.xaml").Contains("Style=\"{StaticResource AppDropDownButtonStyle}\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "CoolingPage.xaml").Contains("Style=\"{StaticResource AppDropDownButtonStyle}\"", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "TemperaturePage.xaml").Contains("Style=\"{StaticResource AppDropDownButtonStyle}\"", StringComparison.Ordinal),
            "Pages must share PagePadding and AppDropDownButtonStyle from SharedResources.xaml.");
        Check(!File.Exists(Path.Combine(Root, "ClevoOpenControl.Core", "Services", "Hardware", "EdidPanelReader.cs")) &&
              !Read("ClevoOpenControl.Views", "Pages", "HardwareInfoPage.xaml.cs").Contains("new HardwareInventoryService", StringComparison.Ordinal),
            "HardwareInfoPage must route inventory capture through HardwareService and remove dead EdidPanelReader.");
    }

    private static void OsdAndAboutContracts()
    {
        string geometry = Read("ClevoOpenControl.Core", "Services", "OsdGeometry.cs");
        string osd = Read("ClevoOpenControl.UI", "Services", "OsdService.cs");
        string app = Read("ClevoOpenControl", "App.xaml.cs");
        string dashboard = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs");
        string about = Read("ClevoOpenControl.Views", "Pages", "AboutPage.xaml");
        string vector = Read("ClevoOpenControl.UI", "Controls", "VectorIcon.cs");
        Check(geometry.Contains("public const double DisabledSlashSizeDip = IconSizeDip;", StringComparison.Ordinal) &&
              geometry.Contains("public const double IconSizeDip = 20;", StringComparison.Ordinal) &&
              osd.Contains("OsdLayout.DisabledSlashSizeDip", StringComparison.Ordinal) &&
              CountIn(osd, "FitInk = true,") == 2 &&
              vector.Contains("FitInkProperty", StringComparison.Ordinal) &&
              vector.Contains("var bounds = geometry.Bounds;", StringComparison.Ordinal) &&
              vector.Contains("new TransformGroup()", StringComparison.Ordinal) &&
              vector.Contains("Math.Abs(scale - 1) > 0.0001", StringComparison.Ordinal) &&
              !osd.Contains("OsdGlyphs.Unlock", StringComparison.Ordinal) &&
              !osd.Contains("public const VectorIconKind Unlock", StringComparison.Ordinal) &&
              app.Contains("FnNotificationGlyph.Lock => OsdGlyphs.Lock", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "FnHotkeyActionService.cs")
                  .Contains("FnNotificationGlyph.Lock, !target", StringComparison.Ordinal) &&
              dashboard.Contains("OsdGlyphs.Lock, disabled: !v", StringComparison.Ordinal) &&
              !app.Contains("OsdGlyphs.Unlock", StringComparison.Ordinal) &&
              !dashboard.Contains("OsdGlyphs.Unlock", StringComparison.Ordinal),
            "OSD lock/unlock feedback must use one lock glyph with a same-size prohibited overlay, optically fitted to the shared 20 DIP ink size.");

        Check(!about.Contains("StretchRows=\"True\"", StringComparison.Ordinal) &&
              about.Contains("x:Name=\"AboutPanel\"", StringComparison.Ordinal),
            "About cards must keep their natural heights so the developer card never stretches with the open-source card.");
        string en = Read("ClevoOpenControl", "Assets", "Lang", "en.json");
        Check(en.Contains("\"Lighting.Effect.FadeInOut\": \"Fade\"", StringComparison.Ordinal) &&
              en.Contains("\"About.ThirdPartyButton\": \"Third-party\"", StringComparison.Ordinal) &&
              en.Contains("\"About.UpstreamButton\": \"Upstream\"", StringComparison.Ordinal) &&
              en.Contains("\"About.CcReferenceButton\": \"CC reference\"", StringComparison.Ordinal),
            "Long English labels must stay short enough not to wrap effect and About buttons.");

        // The DPMS row must stay visible; its label is deliberately short so the value
        // never wraps inside the fixed-width label column of the details dialog.
        string zhHansJson = Read("ClevoOpenControl", "Assets", "Lang", "zh-Hans.json");
        string zhHantJson = Read("ClevoOpenControl", "Assets", "Lang", "zh-Hant.json");
        Check(zhHansJson.Contains("\"DisplayInfo.Dpms\": \"电源管理模式\"", StringComparison.Ordinal) &&
              zhHantJson.Contains("\"DisplayInfo.Dpms\": \"電源管理模式\"", StringComparison.Ordinal) &&
              en.Contains("\"DisplayInfo.Dpms\": \"DPMS\"", StringComparison.Ordinal) &&
              !zhHansJson.Contains("支持电源管理模式", StringComparison.Ordinal) &&
              !zhHantJson.Contains("支援電源管理模式", StringComparison.Ordinal) &&
              !en.Contains("Power management (DPMS)", StringComparison.Ordinal) &&
              dashboard.Contains("DisplayDpmsText(info, loc)", StringComparison.Ordinal) &&
              dashboard.Contains("return modes.Count == 0 ? loc[\"DisplayInfo.None\"]", StringComparison.Ordinal),
            "DPMS must remain in display details with a concise label that does not wrap.");
    }

    private static void SharedRangesAndLayoutAreCentralized()
    {
        string ranges = Read("ClevoOpenControl.Core", "Models", "SettingRanges.cs");
        string geometry = Read("ClevoOpenControl.Core", "Services", "OsdGeometry.cs");
        string osd = Read("ClevoOpenControl.UI", "Services", "OsdService.cs");
        string settings = Read("ClevoOpenControl.Core", "Services", "SettingsService.cs");
        string dashboard = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml.cs");
        string cooling = Read("ClevoOpenControl.Views", "Pages", "CoolingPage.xaml.cs");
        string lighting = Read("ClevoOpenControl.Views", "Pages", "LightingPage.xaml.cs");
        string settingsPage = Read("ClevoOpenControl.Views", "Pages", "SettingsPage.xaml.cs");
        string appEnvironment = Read("ClevoOpenControl.Core", "Services", "AppEnvironment.cs");
        string updater = Read("ClevoOpenControl.Core", "Services", "UpdateCheckScheduler.cs");
        OsdAndAboutContracts();
        Check(ranges.Contains("public readonly record struct ValueRange", StringComparison.Ordinal) &&
              ranges.Contains("public int Normalize(int value, out bool changed)", StringComparison.Ordinal) &&
              ranges.Contains("public static class SettingChoices", StringComparison.Ordinal) &&
              ranges.Contains("TelemetryIntervalMs { get; } = [1000, 2000, 3000, 5000]", StringComparison.Ordinal) &&
              ranges.Contains("OsdDurationMs = new(1000, 5000", StringComparison.Ordinal) &&
              ranges.Contains("KeyboardSleepSeconds = new(5, 43200", StringComparison.Ordinal),
            "Shared value ranges and discrete setting choices must live in SettingRanges/SettingChoices.");
        Check(geometry.Contains("public static class OsdLayout", StringComparison.Ordinal) &&
              geometry.Contains("CardHeightDip = 60", StringComparison.Ordinal) &&
              geometry.Contains("MinWidthDip = 108", StringComparison.Ordinal) &&
              geometry.Contains("IconBadgeSizeDip = 34", StringComparison.Ordinal) &&
              geometry.Contains("OsdLayout.MinWidthDip, OsdLayout.MaxWidthDip", StringComparison.Ordinal) &&
              osd.Contains("OsdLayout.CardHeightDip", StringComparison.Ordinal) &&
              osd.Contains("OsdLayout.IconSizeDip", StringComparison.Ordinal) &&
              osd.Contains("SettingRanges.OsdDurationMs.Clamp(value)", StringComparison.Ordinal) &&
              osd.Contains("SettingRanges.OsdOpacityPercent.Clamp(value)", StringComparison.Ordinal),
            "OSD layout metrics and limits must come from OsdLayout and SettingRanges instead of per-window literals.");
        Check(settings.Contains("SettingRanges.OsdOpacityPercent.Contains", StringComparison.Ordinal) &&
              settings.Contains("SettingRanges.KeyboardSleepSeconds.Normalize", StringComparison.Ordinal) &&
              settings.Contains("SettingChoices.LogRetentionDays", StringComparison.Ordinal) &&
              settings.Contains("SettingRanges.TelemetryIntervalMs.Contains", StringComparison.Ordinal) &&
              appEnvironment.Contains("SettingChoices.LogRetentionDays", StringComparison.Ordinal) &&
              updater.Contains("SettingChoices.UpdateCheckIntervalHours", StringComparison.Ordinal) &&
              dashboard.Contains("SettingRanges.Brightness.Clamp", StringComparison.Ordinal) &&
              cooling.Contains("SettingRanges.FanCurveDuty.Clamp", StringComparison.Ordinal) &&
              lighting.Contains("SettingRanges.KeyboardBrightnessMax.Clamp", StringComparison.Ordinal) &&
              settingsPage.Contains("SettingChoices.TelemetryIntervalMs", StringComparison.Ordinal) &&
              settingsPage.Contains("SettingRanges.OsdOpacityPercent.Clamp", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "PowerLimitTransaction.cs")
                  .Contains("public static class PowerLimits", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "SensorPlausibility.cs")
                  .Contains("MaxGpuTemperatureC = 150", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "ClevoHardware.cs")
                  .Contains("PawnIoDevicePaths", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareFeatures.cs")
                  .Contains("public IFeature<bool> Camera", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareFeatures.cs")
                  .Contains("public IFeature<bool> Touchpad", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareService.System.cs")
                  .Contains("ReadCamera()", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "AppStorage.cs")
                  .Contains("public static class AppFile", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "AppStorage.cs")
                  .Contains("public static class AppJson", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "AppStorage.cs")
                  .Contains("public static class AppLog", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "AppStorage.cs")
                  .Contains("WriteZipAtomic", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "SettingsService.cs")
                  .Contains("AppFile.TryReadText", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "DiagnosticsService.cs")
                  .Contains("AppFile.WriteZipAtomic", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Core", "Services", "AppEnvironment.cs")
                  .Contains("AppLog.Log(message, ex, member, line)", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.Views", "Pages", "CoolingPage.xaml.cs")
                  .Contains("AppFile.WriteAllTextAtomic", StringComparison.Ordinal) &&
              Read("ClevoOpenControl.SetupHelper", "SetupEngine.cs")
                  .Contains("AppFile.AppendTextRotating", StringComparison.Ordinal),
            "Settings validation, pages, hardware limits, feature wrappers and document storage must use the shared ranges, limits, storage and IFeature contracts.");
    }

    private static void SpdxLicenseHeadersPresent()
    {
        HashSet<string> skipDirs = new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".vs", ".tools", "bin", "obj", "target", "publish", "dist", "artifacts",
        };
        List<string> missing = [];
        Stack<string> pending = new();
        pending.Push(Root);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                string name = Path.GetFileName(sub);
                if (!skipDirs.Contains(name)) pending.Push(sub);
            }
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext is not (".cs" or ".rs" or ".xaml" or ".ps1")) continue;
                string text = File.ReadAllText(file).TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal);
                bool ok = ext switch
                {
                    ".cs" or ".rs" => text.StartsWith(
                        "// SPDX-FileCopyrightText: 1582130940\n// SPDX-License-Identifier: GPL-3.0-or-later\n",
                        StringComparison.Ordinal),
                    ".ps1" => text.StartsWith(
                        "# SPDX-FileCopyrightText: 1582130940\n# SPDX-License-Identifier: GPL-3.0-or-later\n",
                        StringComparison.Ordinal),
                    ".xaml" => text.StartsWith(
                        "<!--\n  SPDX-FileCopyrightText: 1582130940\n  SPDX-License-Identifier: GPL-3.0-or-later\n-->\n",
                        StringComparison.Ordinal),
                    _ => true,
                };
                if (!ok) missing.Add(Path.GetRelativePath(Root, file));
            }
        }
        Check(missing.Count == 0,
            "Source files missing SPDX license headers: " + string.Join(", ", missing.Take(10)) +
            (missing.Count > 10 ? $" (+{missing.Count - 10} more)" : string.Empty));
    }

}
