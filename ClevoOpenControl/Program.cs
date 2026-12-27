// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using ClevoOpenControl.Services;

namespace ClevoOpenControl;

/// <summary>
/// Application entry point. <c>--shell</c> runs the headless background shell without
/// initializing WinUI; every other launch starts the WinUI application.
/// </summary>
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(a => a.Equals(ShellProcess.ShellSwitch, StringComparison.OrdinalIgnoreCase)))
            return ShellHost.Run(args);
        return RunUi();
    }

    // Kept out of Main so JIT compiling the shell path never resolves WinUI assemblies.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunUi()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(_ =>
        {
            var context = new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            App.XamlGeneratedCreateApplicationInstance();
        });
        return 0;
    }
}
