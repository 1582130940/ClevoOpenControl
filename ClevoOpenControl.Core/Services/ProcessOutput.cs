// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace ClevoOpenControl.Services;

/// <summary>Outcome of one bounded child-process capture.</summary>
public readonly record struct ProcessCapture(
    int ExitCode,
    string Output,
    string Error,
    bool Started,
    bool TimedOut,
    bool OutputComplete)
{
    public bool Success => Started && !TimedOut && OutputComplete && ExitCode == 0;

    public string Combined => string.IsNullOrWhiteSpace(Error) ? Output
        : string.IsNullOrWhiteSpace(Output) ? Error
        : Output.TrimEnd() + "\n" + Error.Trim();
}

/// <summary>
/// Bounded process output capture. Output beyond the limit is discarded while the pipe keeps
/// being drained, so a noisy or compromised helper process cannot exhaust memory or block.
/// </summary>
public static class ProcessOutput
{
    public const int DefaultMaxChars = 1024 * 1024;

    public static async Task<string> ReadBoundedAsync(TextReader reader, int maxChars = DefaultMaxChars)
    {
        if (maxChars < 1) maxChars = 1;
        var builder = new StringBuilder(Math.Min(maxChars, 4096));
        var buffer = new char[4096];
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
            if (read <= 0) break;
            int room = maxChars - builder.Length;
            if (room <= 0) continue;
            builder.Append(buffer, 0, Math.Min(room, read));
        }
        return builder.ToString();
    }

    /// <summary>
    /// Runs a child process with concurrent bounded pipe drains, a hard exit timeout and a
    /// bounded post-exit drain wait. Never throws for start failures or timeouts.
    /// </summary>
    public static ProcessCapture RunCaptured(ProcessStartInfo psi, int timeoutMs,
        int drainTimeoutMs = 2000, int killDrainMs = 500, bool killTree = true)
    {
        try
        {
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using var proc = Process.Start(psi);
            if (proc is null) return new ProcessCapture(-1, string.Empty, string.Empty, false, false, false);
            var stdoutTask = ReadBoundedAsync(proc.StandardOutput);
            var stderrTask = ReadBoundedAsync(proc.StandardError);
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(killTree); } catch { }
                try { Task.WaitAll([stdoutTask, stderrTask], killDrainMs); } catch { }
                return new ProcessCapture(-1, Partial(stdoutTask), Partial(stderrTask), true, true, false);
            }
            bool complete;
            try { complete = Task.WaitAll([stdoutTask, stderrTask], drainTimeoutMs); }
            catch { complete = false; }
            return new ProcessCapture(proc.ExitCode, Partial(stdoutTask), Partial(stderrTask), true, false, complete);
        }
        catch
        {
            return new ProcessCapture(-1, string.Empty, string.Empty, false, false, false);
        }
    }

    private static string Partial(Task<string> task)
    {
        try { return task.IsCompletedSuccessfully ? task.Result : string.Empty; }
        catch { return string.Empty; }
    }
}
