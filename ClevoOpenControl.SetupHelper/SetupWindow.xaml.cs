// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoOpenControl.Controls;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl.SetupHelper;

public partial class SetupWindow : FluentWindow
{
    private readonly SetupOptions _options;
    private readonly DispatcherTimer _copyResetTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private bool _running;
    private int _exitCode;
    private string _lastLog = string.Empty;
    private bool _rebootRequired;

    public SetupWindow(SetupOptions options)
    {
        _options = options;
        InitializeComponent();
        DialogPlacement.Prepare(this);
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            CopyLogButton.Content = SetupText.T("CopyLog");
        };
        Closed += (_, _) => _copyResetTimer.Stop();
        ApplyTexts();
        Loaded += async (_, _) => await RunAsync();
    }

    private void ApplyTexts()
    {
        string title = SetupText.T("AppTitle");
        Title = title;
        DialogTitleBar.Title = title;
        TitleText.Text = title;
        SubtitleText.Text = SetupText.T("Subtitle");
        ProgressTitle.Text = SetupText.T("ProgressTitle");
        LogTitle.Text = SetupText.T("LogTitle");
        ComponentTitle.Text = SetupText.T("ComponentsTitle");
        PawnTitle.Text = SetupText.T("PawnIoTitle");
        AcpiTitle.Text = SetupText.T("AcpiTitle");
        RerunButton.Content = SetupText.T("Rerun");
        CloseButton.Content = SetupText.T("Close");
        DialogTitleBar.CloseDisabledToolTip = SetupText.T("ClosingBlocked");
        CopyLogButton.Content = SetupText.T("CopyLog");
        SetInfo(AdminBar, true,
            SetupEngine.IsAdministrator() ? Wpf.Ui.Controls.InfoBarSeverity.Success : Wpf.Ui.Controls.InfoBarSeverity.Warning,
            SetupEngine.IsAdministrator() ? SetupText.T("AdminOk") : SetupText.T("AdminNeeded"),
            _options.DryRun ? SetupText.T("DryRun") : string.Empty);
    }

    private static void SetInfo(Wpf.Ui.Controls.InfoBar bar, bool open, Wpf.Ui.Controls.InfoBarSeverity severity, string title, string message)
    {
        bar.IsOpen = open;
        bar.Severity = severity;
        bar.Title = title;
        bar.Message = message;
    }

    private async Task RunAsync()
    {
        if (_running) return;
        _running = true;
        _exitCode = 0;
        _rebootRequired = false;
        _copyResetTimer.Stop();
        CopyLogButton.Content = SetupText.T("CopyLog");
        RerunButton.IsEnabled = false;
        CloseButton.IsEnabled = false;
        CloseButton.ToolTip = SetupText.T("ClosingBlocked");
        DialogTitleBar.CloseEnabled = false;
        ActivityBar.Visibility = Visibility.Visible;
        ActivityBar.IsIndeterminate = true;
        SetStatus(ComponentGlyph, ComponentStatusText, null, SetupText.T("Ready"));
        SetStatus(PawnGlyph, PawnStatusText, null, SetupText.T("Ready"));
        SetStatus(AcpiGlyph, AcpiStatusText, null, SetupText.T("Ready"));
        LogBox.Text = SetupText.T("Running");

        try
        {
            _exitCode = await Task.Run(() => SetupEngine.Run(_options, report =>
            {
                Dispatcher.BeginInvoke(() => ApplyReport(report));
            }));
        }
        catch (Exception ex)
        {
            _exitCode = 1;
            LogBox.Text += Environment.NewLine + ex.Message;
        }
        finally
        {
            _running = false;
            ActivityBar.IsIndeterminate = false;
            ActivityBar.Visibility = Visibility.Collapsed;
            RerunButton.IsEnabled = true;
            CloseButton.IsEnabled = true;
            CloseButton.ToolTip = null;
            DialogTitleBar.CloseEnabled = true;
            if (_exitCode == 0 && _rebootRequired)
            {
                SetInfo(AdminBar, true, Wpf.Ui.Controls.InfoBarSeverity.Warning,
                    SetupText.T("FinishedReboot"), SetupText.T("FinishedRebootMsg"));
            }
            else if (_exitCode == 0)
            {
                SetInfo(AdminBar, true, Wpf.Ui.Controls.InfoBarSeverity.Success,
                    SetupText.T("FinishedOk"), string.Empty);
            }
            else
            {
                SetInfo(AdminBar, true, Wpf.Ui.Controls.InfoBarSeverity.Warning,
                    SetupText.T("FinishedWarn"), SetupText.T(_exitCode == SetupEngine.CleanupIncomplete
                        ? "DriverCleanupPartial" : "FinishedWarnMsg"));
            }
        }
    }

    private void ApplyReport(SetupReport report)
    {
        if (!string.IsNullOrEmpty(report.NewLogLine) && report.LogLine.Length > 0)
        {
            _lastLog = report.LogLine;
            LogBox.Text = _lastLog;
            LogBox.ScrollToEnd();
        }
        _rebootRequired = report.RebootRequired;
        SetStatus(ComponentGlyph, ComponentStatusText, report.ComponentsOk, report.ComponentsStatus);
        SetStatus(PawnGlyph, PawnStatusText, report.PawnIoOk, report.PawnIoStatus);
        SetStatus(AcpiGlyph, AcpiStatusText, report.AcpiOk, report.AcpiStatus);
        if (report.Done)
        {
            ActivityBar.Visibility = Visibility.Collapsed;
        }
    }

    private static void SetStatus(System.Windows.Controls.TextBlock glyph, System.Windows.Controls.TextBlock text, bool? ok, string message)
    {
        text.Text = message;
        if (ok is null)
        {
            glyph.Text = "\uE946";
            glyph.Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A));
        }
        else if (ok == true)
        {
            glyph.Text = "\uE73E";
            glyph.Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x5B));
        }
        else
        {
            glyph.Text = "\uE711";
            glyph.Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38));
        }
    }

    private async void RerunButton_Click(object sender, RoutedEventArgs e)
    {
        await RunAsync();
    }

    private void CopyLogButton_Click(object sender, RoutedEventArgs e)
    {
        string text = LogBox.Text;
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            return;
        }
        CopyLogButton.Content = SetupText.T("Copied");
        _copyResetTimer.Stop();
        _copyResetTimer.Start();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Closing the window while a driver install is in progress would kill the helper mid-run.
        if (_running)
        {
            e.Cancel = true;
            return;
        }
        base.OnClosing(e);
    }
}
