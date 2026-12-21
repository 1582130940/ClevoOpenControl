// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        AppEnvironment.ParseArgs(["--safe-mode"]);
        int passed = 0, failed = 0;
        foreach (var suite in typeof(Program).Assembly.GetTypes()
                     .Where(t => t.IsClass && t.Name.EndsWith("Tests", StringComparison.Ordinal))
                     .OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            try
            {
                var run = suite.GetMethod("Run", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                    ?? throw new MissingMethodException(suite.Name, "Run");
                if (run.Invoke(null, null) is Task task) task.GetAwaiter().GetResult();
                Console.WriteLine($"PASS {suite.Name}");
                passed++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FAIL {suite.Name}: {ex.GetBaseException()}");
                failed++;
            }
        }
        Console.WriteLine($"Suites: {passed} passed, {failed} failed");
        return failed == 0 && passed > 0 ? 0 : 1;
    }
}
