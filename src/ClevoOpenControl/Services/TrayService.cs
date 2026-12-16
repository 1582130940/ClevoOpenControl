// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Windows.Forms;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services;

public sealed class TrayMenuEventArgs : EventArgs
{
    public TrayMenuEventArgs(int screenX, int screenY)
    {
        ScreenX = screenX;
        ScreenY = screenY;
    }
    public int ScreenX { get; }
    public int ScreenY { get; }
}

/// <summary>
/// System tray icon. Left double-click shows the window; right-click raises
/// MenuRequested so the app can present the rich Fluent tray menu window.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Func<PowerMode> _getMode;

    public event EventHandler? ShowRequested;
    public event EventHandler<TrayMenuEventArgs>? MenuRequested;

    public TrayService(Func<PowerMode> getMode)
    {
        _getMode = getMode;
        Icon? icon = null;
        try
        {
            var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (resource?.Stream is not null)
            {
                using var stream = resource.Stream;
                icon = new Icon(stream);
            }
        }
        catch { }
        if (icon is null)
        {
            try
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe)) icon = Icon.ExtractAssociatedIcon(exe);
            }
            catch { }
        }
        _notifyIcon = new NotifyIcon
        {
            Icon = icon ?? SystemIcons.Application,
            Visible = true,
        };
        _notifyIcon.DoubleClick += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);
        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            MenuRequested?.Invoke(this, new TrayMenuEventArgs(Cursor.Position.X, Cursor.Position.Y));
        };
        LocalizationService.Instance.LanguageChanged += (_, _) => RefreshTexts();
        RefreshTexts();
    }

    public void RefreshTexts()
    {
        _notifyIcon.Text = $"{AppEnvironment.AppName} {AppEnvironment.VersionOnly}";
    }

    public void RefreshModeChecks() => RefreshTexts();

    public void ShowBalloon(string title, string message)
    {
        try { _notifyIcon.ShowBalloonTip(2500, title, message, ToolTipIcon.Info); }
        catch { }
    }

    public void Dispose()
    {
        try { _notifyIcon.Visible = false; _notifyIcon.Dispose(); } catch { }
    }
}
