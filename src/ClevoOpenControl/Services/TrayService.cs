// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services;

/// <summary>System tray icon with Show / Switch mode / Exit context menu.</summary>
public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _showItem;
    private readonly ToolStripMenuItem _modeMenu;
    private readonly ToolStripMenuItem _performanceItem;
    private readonly ToolStripMenuItem _entertainmentItem;
    private readonly ToolStripMenuItem _quietItem;
    private readonly ToolStripMenuItem _exitItem;
    private readonly Func<PowerMode> _getMode;

    public event EventHandler? ShowRequested;
    public event EventHandler<PowerMode>? ModeRequested;
    public event EventHandler? ExitRequested;

    public TrayService(Func<PowerMode> getMode)
    {
        _getMode = getMode;
        _menu = new ContextMenuStrip();

        _showItem = new ToolStripMenuItem();
        _showItem.Click += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);

        _modeMenu = new ToolStripMenuItem();
        _performanceItem = new ToolStripMenuItem { Tag = PowerMode.Performance };
        _entertainmentItem = new ToolStripMenuItem { Tag = PowerMode.Entertainment };
        _quietItem = new ToolStripMenuItem { Tag = PowerMode.Quiet };
        foreach (var item in new[] { _performanceItem, _entertainmentItem, _quietItem })
        {
            item.Click += (s, _) =>
            {
                if (s is ToolStripMenuItem { Tag: PowerMode mode })
                    ModeRequested?.Invoke(this, mode);
                RefreshModeChecks();
            };
            _modeMenu.DropDownItems.Add(item);
        }
        _modeMenu.DropDownOpening += (_, _) => RefreshModeChecks();

        _exitItem = new ToolStripMenuItem();
        _exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        _menu.Items.Add(_showItem);
        _menu.Items.Add(_modeMenu);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_exitItem);

        Icon? icon = null;
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe)) icon = Icon.ExtractAssociatedIcon(exe);
        }
        catch { }
        _notifyIcon = new NotifyIcon
        {
            Icon = icon ?? SystemIcons.Application,
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _notifyIcon.DoubleClick += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);
        LocalizationService.Instance.LanguageChanged += (_, _) => RefreshTexts();
        RefreshTexts();
        RefreshModeChecks();
    }

    public void RefreshTexts()
    {
        var loc = LocalizationService.Instance;
        _showItem.Text = loc["Tray.Show"];
        _modeMenu.Text = loc["Tray.SwitchMode"];
        _performanceItem.Text = loc["Mode.Performance"];
        _entertainmentItem.Text = loc["Mode.Entertainment"];
        _quietItem.Text = loc["Mode.Quiet"];
        _exitItem.Text = loc["Tray.Exit"];
        _notifyIcon.Text = $"{AppEnvironment.AppName} {AppEnvironment.VersionOnly}";
    }

    public void RefreshModeChecks()
    {
        var mode = _getMode();
        _performanceItem.Checked = mode == PowerMode.Performance;
        _entertainmentItem.Checked = mode == PowerMode.Entertainment;
        _quietItem.Checked = mode == PowerMode.Quiet;
    }

    public void ShowBalloon(string title, string message)
    {
        try { _notifyIcon.ShowBalloonTip(2500, title, message, ToolTipIcon.Info); }
        catch { }
    }

    public void Dispose()
    {
        try { _notifyIcon.Visible = false; _notifyIcon.Dispose(); } catch { }
        try { _menu.Dispose(); } catch { }
    }
}
