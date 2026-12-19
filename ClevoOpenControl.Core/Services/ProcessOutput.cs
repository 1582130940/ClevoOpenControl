// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace ClevoOpenControl.Services;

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
}
