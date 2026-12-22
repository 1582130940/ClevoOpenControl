// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

internal static class SettingsNavigationTests
{
    internal static void Run()
    {
        const string install = @"C:\Program Files\Clevo Open Control";
        const string logs = @"D:\便携版, A & B\logs";
        foreach (var (input, expected) in new[] { (install + @"\", install), (logs, logs), (@"D:\", @"D:\") })
        {
            var info = AppEnvironment.CreateFolderStartInfo(input);
            if (info is null || !info.UseShellExecute || info.Verb != "open" || info.FileName != expected ||
                info.Arguments.Length != 0 || info.ArgumentList.Count != 0)
                throw new Exception("The directory must be the shell target, not a command-line argument");
        }
        foreach (var input in new string?[] { null, " ", "D:", @"\logs", @"..\logs", "shell:Personal" })
            if (AppEnvironment.CreateFolderStartInfo(input) is not null)
                throw new Exception("A non-absolute folder target was accepted");

        const string releases = $"https://github.com/{AppEnvironment.GitHubOwner}/{AppEnvironment.GitHubRepo}/releases";
        const string saved = releases + "/tag/v2";
        const string cached = releases + "/tag/v1";
        if (AppEnvironment.ResolveReleaseUrl(saved, cached) != saved ||
            AppEnvironment.ResolveReleaseUrl(null, releases) != releases ||
            AppEnvironment.ResolveReleaseUrl(null, null) != releases + "/latest")
            throw new Exception("Unexpected release page priority or default");

        foreach (var invalid in new[] { " ", "not a URL", "file:///C:/app.exe", "https://github.com/other/repo/releases",
                     releases + "/tag/", releases + "/download/v1/setup.exe" })
            if (AppEnvironment.ResolveReleaseUrl(invalid, cached) != cached ||
                AppEnvironment.ResolveReleaseUrl(invalid, invalid) != AppEnvironment.ReleaseUrl)
                throw new Exception("An invalid release URL blocked the fallback");
    }
}
