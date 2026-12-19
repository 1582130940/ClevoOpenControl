// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Management;

namespace ClevoOpenControl.Services;

/// <summary>
/// Enumerates WMI results while deterministically disposing the result collection and each
/// ManagementObject. Foreach loops over <c>searcher.Get()</c> otherwise leave COM wrappers to
/// finalizers, which can grow unmanaged WMI memory between collections during polling.
/// </summary>
public static class WmiQuery
{
    public static IEnumerable<ManagementObject> Objects(ManagementObjectSearcher searcher)
    {
        using var results = searcher.Get();
        foreach (ManagementObject obj in results)
        {
            using (obj)
            {
                yield return obj;
            }
        }
    }
}
