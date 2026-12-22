// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;
using ActionButton = Wpf.Ui.Controls.Button;

namespace ClevoOpenControl.Tests;

internal static class ControlMetricsTests
{
    internal static void Run()
    {
        Check(AppEnvironment.IsSafeMode && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
            "Control metrics require the offline STA runner");
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ApplicationResourceLoader.EnsureLoaded();
        var loc = LocalizationService.Instance;
        var previous = loc.CurrentLanguage;
        try
        {
            foreach (string language in new[] { "zh-CN", "zh-TW", "en" })
            {
                loc.ApplyPreference(language);
                CheckCaptions(app, loc);
                foreach (string style in new[] { "AppButtonStyle", "CompactAppButtonStyle" })
                {
                    foreach (string key in new[] { "Common.Apply", "Common.Refresh", "Controls.Pl.Apply", "Window.Close" })
                        CheckButton(app, style, loc[key], shortLabel: true);
                    CheckButton(app, style, loc["Settings.ExportDiagnostics"], shortLabel: false);
                    CheckButton(app, style, loc["About.RepositoryButton"], shortLabel: false, withIcon: true);
                }
            }
        }
        finally { loc.ApplyPreference(previous); }
        Check(app.Windows.Count == 0 && DchuProtocol.LoadedPath is null, "A control check started the shell or DCHU");
    }

    private static void CheckCaptions(Application app, ILocalizationService loc)
    {
        var text = (FontFamily)app.FindResource("AppFontFamily");
        var symbols = (FontFamily)app.FindResource("IconFontFamily");
        foreach (var (style, glyph, key) in new[]
        {
            ("CaptionButtonStyle", "\uE921", "Window.Minimize"),
            ("CaptionButtonStyle", "\uE922", "Window.Maximize"),
            ("CaptionButtonStyle", "\uE923", "Window.Restore"),
            ("WindowCloseButtonStyle", "\uE8BB", "Window.Close"),
            ("ThemeGlyphButtonStyle", "\uE708", "Theme.SwitchTooltip"),
        })
        {
            string label = loc[key];
            var button = new Button { Style = (Style)app.FindResource(style), Content = glyph, ToolTip = label };
            Layout(button);
            var icon = ((Border)VisualTreeHelper.GetChild(button, 0)).Child as TextBlock;
            Check(button.FontFamily.Equals(text) && icon?.FontFamily.Equals(symbols) == true && icon.Text == glyph &&
                AutomationProperties.GetName(button) == label, $"{style} must limit the icon font to its glyph");
            var tip = new ToolTip { Style = (Style)app.FindResource(typeof(ToolTip)), Content = label, PlacementTarget = button };
            Layout(tip);
            Check(!tip.IsOpen && tip.FontFamily.Equals(text) && tip.ActualWidth > 0 && tip.ActualHeight > 0 &&
                TextOptions.GetTextFormattingMode(tip) == TextFormattingMode.Display &&
                TextOptions.GetTextRenderingMode(tip) == TextRenderingMode.ClearType,
                $"{key} inherited the icon font or lost its label");
        }
        var title = new DialogTitleBar { ShowMinimize = true };
        Layout(title);
        Check(Equals(title.MinimizeButton.ToolTip, loc["Window.Minimize"]) && Equals(title.CloseButton.ToolTip, loc["Window.Close"]),
            "Dialog caption tooltips do not match the selected language");
    }

    private static void CheckButton(Application app, string style, string label, bool shortLabel, bool withIcon = false)
    {
        var button = new ActionButton { Style = (Style)app.FindResource(style), Content = label };
        if (withIcon) button.Icon = new VectorIcon { Kind = VectorIconKind.Code, Width = 16, Height = 16 };
        Layout(button);
        var content = (ContentPresenter)button.Template.FindName("ContentPresenter", button);
        var icon = (ContentPresenter)button.Template.FindName("ControlIcon", button);
        var first = withIcon ? icon : content;
        double left = first.TranslatePoint(new Point(), button).X;
        double right = button.ActualWidth - content.TranslatePoint(new Point(content.ActualWidth, 0), button).X;
        double center = content.TranslatePoint(new Point(0, content.ActualHeight / 2), button).Y;
        Check(button.ActualWidth >= 72 && button.ActualHeight == 32 && (!shortLabel || button.ActualWidth <= 73) &&
            Math.Abs(left - right) <= 1 && Math.Abs(center - 16) <= 1 && content.ActualWidth > 0 && left >= 7 &&
            (withIcon ? icon.ActualWidth > 0 : icon.Visibility == Visibility.Collapsed),
            $"{style} {label}: {button.RenderSize}, left={left}, right={right}, center={center}");
    }

    private static void Layout(FrameworkElement element)
    {
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        element.Arrange(new Rect(element.DesiredSize));
        element.UpdateLayout();
        Check(!element.IsLoaded && PresentationSource.FromVisual(element) is null, "Control attached to a desktop window");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
