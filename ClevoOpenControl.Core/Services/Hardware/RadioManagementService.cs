// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Windows Radio Management Service system radio state (airplane mode) through the documented
/// private COM interface used by community tools: CLSID 581333f6-28db-41be-bc7a-ff201f12f3f6,
/// IID db3afbfb-08e6-46c6-aa70-bf9a34c30ab7. Two unused vtable slots precede GetSystemRadioState;
/// SetSystemState(1) enables radios (airplane off), SetSystemState(0) enables airplane mode.
/// </summary>
public static class RadioManagementService
{
    private static readonly Guid ClassId = new("581333f6-28db-41be-bc7a-ff201f12f3f6");

    [ComImport]
    [Guid("db3afbfb-08e6-46c6-aa70-bf9a34c30ab7")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRadioManager
    {
        [PreserveSig] int UnusedSlot3();
        [PreserveSig] int UnusedSlot4();
        [PreserveSig] int GetSystemRadioState(out int radioState, out int secondaryState, out uint reason);
        [PreserveSig] int SetSystemState(int enableRadios);
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    public static bool TryGetAirplaneMode(out bool airplaneEnabled)
    {
        airplaneEnabled = false;
        if (AppEnvironment.IsSafeMode) return false;
        IRadioManager? radio = null;
        bool coInitialized = false;
        try
        {
            radio = CreateManager(out coInitialized);
            if (radio is null) return false;
            int hr = radio.GetSystemRadioState(out int radiosOn, out _, out _);
            if (hr != 0) return false;
            if (radiosOn == 0) { airplaneEnabled = true; return true; }
            if (radiosOn == 1) { airplaneEnabled = false; return true; }
            return false;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Airplane mode read failed", ex);
            return false;
        }
        finally
        {
            if (radio is not null) { try { Marshal.FinalReleaseComObject(radio); } catch { } }
            if (coInitialized) CoUninitialize();
        }
    }

    public static bool SetAirplaneMode(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) return true;
        IRadioManager? radio = null;
        bool coInitialized = false;
        try
        {
            radio = CreateManager(out coInitialized);
            if (radio is null) return false;
            // The service flag enables radios, which disables airplane mode.
            int hr = radio.SetSystemState(enabled ? 0 : 1);
            if (hr != 0) return false;
            // Wait briefly for Windows to report the target state.
            for (int i = 0; i < 40; i++)
            {
                if (TryGetAirplaneMode(out bool current) && current == enabled) return true;
                Thread.Sleep(50);
            }
            return false;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Airplane mode write failed", ex);
            return false;
        }
        finally
        {
            if (radio is not null) { try { Marshal.FinalReleaseComObject(radio); } catch { } }
            if (coInitialized) CoUninitialize();
        }
    }

    private static IRadioManager? CreateManager(out bool coInitialized)
    {
        coInitialized = false;
        // Ignore RPC_E_CHANGED_MODE when the caller is already in an STA apartment; only balance
        // CoUninitialize when this call actually initialized the apartment.
        const int RpcEChangedMode = unchecked((int)0x80010106);
        int hr = CoInitializeEx(IntPtr.Zero, 0x0);
        if (hr < 0 && hr != RpcEChangedMode) return null;
        coInitialized = hr >= 0;
        var type = Type.GetTypeFromCLSID(ClassId);
        if (type is null) return null;
        object? instance = Activator.CreateInstance(type);
        if (instance is IRadioManager manager) return manager;
        if (instance is not null) { try { Marshal.ReleaseComObject(instance); } catch { } }
        return null;
    }
}
