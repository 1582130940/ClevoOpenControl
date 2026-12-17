// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.SetupHelper;

public sealed class SetupOptions
{
    public bool Silent { get; init; }
    public bool Interactive { get; init; }
    public bool DryRun { get; init; }
    public bool CheckAcpi { get; init; }
    public bool Prompt { get; init; }
    public string? Language { get; init; }

    public static SetupOptions Parse(string[] args)
    {
        string? language = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--lang", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                language = args[i + 1];
                i++;
            }
            else if (args[i].StartsWith("--lang=", StringComparison.OrdinalIgnoreCase))
            {
                language = args[i]["--lang=".Length..];
            }
        }
        return new SetupOptions
        {
            Silent = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase)),
            Interactive = args.Any(a => a.Equals("--interactive", StringComparison.OrdinalIgnoreCase)),
            DryRun = args.Any(a => a.Equals("--dry-run", StringComparison.OrdinalIgnoreCase)),
            CheckAcpi = args.Any(a => a.Equals("--check-acpi", StringComparison.OrdinalIgnoreCase)),
            Prompt = args.Any(a => a.Equals("--prompt", StringComparison.OrdinalIgnoreCase)),
            Language = language,
        };
    }
}
