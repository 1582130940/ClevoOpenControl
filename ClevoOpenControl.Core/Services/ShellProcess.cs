// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace ClevoOpenControl.Services;

/// <summary>Window placement persisted across the on-demand UI process lifetime.</summary>
public sealed record SavedShellWindowState(string Tag, bool Maximized, double X, double Y, double Width, double Height);

/// <summary>
/// Coordinates the lightweight background shell process and the on-demand WinUI UI process.
/// The shell owns tray, OSD, hotkeys, background telemetry and the fan scheduler while the
/// main window is closed; opening the window starts the UI process, which sets
/// <see cref="UiReadyEventName"/> after its startup and makes the shell exit. Closing the
/// window starts the shell again and exits the UI process.
/// </summary>
public static class ShellProcess
{
    public const string ShellSwitch = "--shell";
    public const string ReuseCapabilitiesSwitch = "--reuse-capabilities";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string Prefix => AppEnvironment.IsSafeMode ? @"Local\ClevoOpenControl.Safe." : @"Local\ClevoOpenControl.";
    public static string ShellMutexName => Prefix + "ShellInstance";
    public static string ShellReadyEventName => Prefix + "ShellReady";
    public static string UiReadyEventName => Prefix + "UiReady";
    private static string WindowStateFile => Path.Combine(AppEnvironment.AppDataDir, "shell-window.json");

    /// <summary>True while a background shell instance holds its single-instance mutex.</summary>
    public static bool IsShellRunning()
    {
        try
        {
            using var mutex = Mutex.OpenExisting(ShellMutexName);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static Mutex? TryAcquireShellMutex()
    {
        try
        {
            var mutex = new Mutex(true, ShellMutexName, out bool created);
            if (created) return mutex;
            mutex.Dispose();
            return null;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Shell mutex failed", ex);
            return null;
        }
    }

    public static void SignalShellReady()
    {
        try
        {
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ShellReadyEventName);
            ready.Set();
        }
        catch (Exception ex) { AppEnvironment.Log("Shell ready signal failed", ex); }
    }

    public static void ResetShellReady()
    {
        try
        {
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ShellReadyEventName);
            ready.Reset();
        }
        catch { }
    }

    public static bool WaitShellReady(TimeSpan timeout)
    {
        try
        {
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ShellReadyEventName);
            return ready.WaitOne(timeout);
        }
        catch
        {
            return false;
        }
    }

    public static EventWaitHandle CreateUiReadyEvent() =>
        new(false, EventResetMode.ManualReset, UiReadyEventName);

    public static void ResetUiReady()
    {
        try
        {
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, UiReadyEventName);
            ready.Reset();
        }
        catch { }
    }

    public static void SignalUiReady()
    {
        try
        {
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, UiReadyEventName);
            ready.Set();
        }
        catch (Exception ex) { AppEnvironment.Log("UI ready signal failed", ex); }
    }

    /// <summary>
    /// Ensures a ready background shell is running. An existing shell is reused only while its
    /// ready event is set; a shell that is still starting is awaited, and a shell that is
    /// exiting (for example while the UI opens) is allowed to release its mutex before a fresh
    /// shell is launched.
    /// </summary>
    public static bool TryStartShell(TimeSpan timeout)
    {
        long deadline = Environment.TickCount64 + Math.Max(1, (long)timeout.TotalMilliseconds);
        if (IsShellRunning())
        {
            if (WaitShellReady(TimeSpan.FromMilliseconds(200))) return true;
            while (IsShellRunning() && Environment.TickCount64 < deadline)
            {
                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0) break;
                if (WaitShellReady(TimeSpan.FromMilliseconds(Math.Min(250, remaining)))) return true;
            }
            if (IsShellRunning()) return false;
        }
        string exe = Path.Combine(AppEnvironment.BaseDirectory, "ClevoOpenControl.exe");
        if (!File.Exists(exe)) return false;
        try
        {
            ResetShellReady();
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = ShellSwitch + " " + ReuseCapabilitiesSwitch,
                WorkingDirectory = AppEnvironment.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Shell launch failed", ex);
            return false;
        }
        long launchDeadline = Environment.TickCount64 + Math.Max(1, (long)timeout.TotalMilliseconds);
        while (Environment.TickCount64 < launchDeadline)
        {
            long remaining = launchDeadline - Environment.TickCount64;
            if (remaining <= 0) break;
            if (WaitShellReady(TimeSpan.FromMilliseconds(Math.Min(250, remaining)))) return true;
        }
        return false;
    }

    public static void SaveWindowState(SavedShellWindowState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(WindowStateFile)!);
            string temp = WindowStateFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temp, WindowStateFile, overwrite: true);
        }
        catch (Exception ex) { AppEnvironment.Log("Shell window state save failed", ex); }
    }

    public static SavedShellWindowState? LoadWindowState()
    {
        try
        {
            if (!File.Exists(WindowStateFile)) return null;
            return JsonSerializer.Deserialize<SavedShellWindowState>(File.ReadAllText(WindowStateFile), JsonOptions);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Shell window state load failed", ex);
            return null;
        }
    }

    public static void DeleteWindowState()
    {
        try { if (File.Exists(WindowStateFile)) File.Delete(WindowStateFile); } catch { }
    }
}
