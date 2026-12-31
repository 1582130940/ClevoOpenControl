// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Direct read-only NVIDIA Management Library (nvml.dll) telemetry access. Replaces the
/// nvidia-smi process spawn on the hot telemetry path; the management CLI stays as fallback
/// and for power-limit writes. The DLL is loaded only from trusted driver locations.
/// </summary>
internal sealed class NvmlClient : IDisposable
{
    private const int RetryDelaySeconds = 30;
    private const uint NvmlTemperatureGpu = 0;
    private const uint NvmlClockGraphics = 0;
    private const uint NvmlClockMemory = 2;
    private const uint NvmlFieldMemoryTemp = 82;
    private const uint NvmlFieldReturnSuccess = 0;
    private const uint NvmlValueTypeDouble = 0;
    private const uint NvmlValueTypeUnsignedInt = 1;
    private const uint NvmlValueTypeUnsignedLongLong = 3;
    private const uint NvmlValueTypeSignedLongLong = 4;
    private const uint NvmlValueTypeSignedInt = 5;
    private const uint NvmlValueTypeUnsignedShort = 6;

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ShutdownDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetCountDelegate(out uint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetHandleDelegate(uint index, out IntPtr device);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetNameDelegate(IntPtr device, [Out] byte[] name, uint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetTemperatureDelegate(IntPtr device, uint sensor, out uint temperature);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetPowerUsageDelegate(IntPtr device, out uint milliwatts);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetUtilizationDelegate(IntPtr device, out NvmlUtilization utilization);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetClockInfoDelegate(IntPtr device, uint clockType, out uint megahertz);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetMaxClockInfoDelegate(IntPtr device, uint clockType, out uint megahertz);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetMemoryBusWidthDelegate(IntPtr device, out uint busWidthBits);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetMemoryInfoDelegate(IntPtr device, out NvmlMemory memory);

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlFieldValue
    {
        public uint FieldId;
        public uint ScopeId;
        public long Timestamp;
        public long LatencyUsec;
        public uint ValueType;
        public uint NvmlReturn;
        public ulong Value;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetFieldValuesDelegate(IntPtr device, uint valuesCount, ref NvmlFieldValue values);

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlPowerLimitV2
    {
        public uint Version;
        public byte Scope;
        private byte Pad1, Pad2, Pad3;
        public uint LimitMw;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetPowerLimitV2Delegate(IntPtr device, ref NvmlPowerLimitV2 limit);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetPowerLimitDelegate(IntPtr device, uint milliwatts);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetPowerManagementModeDelegate(IntPtr device, out int mode);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetPowerManagementLimitDelegate(IntPtr device, out uint milliwatts);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetClocksThrottleReasonsDelegate(IntPtr device, out ulong reasons);

    internal struct NvmlSample
    {
        public double? Usage;
        public double? ClockMhz;
        public double? MemClockMhz;
        public double? TempC;
        public double? MemTempC;
        public double? PowerW;
        public double? MemUsedMb;
        public double? MemTotalMb;
        public uint? MaxMemClockMhz;
        public uint? MemBusWidthBits;

        public bool HasAny =>
            Usage.HasValue || ClockMhz.HasValue || MemClockMhz.HasValue || TempC.HasValue ||
            MemTempC.HasValue || PowerW.HasValue || MemUsedMb.HasValue || MemTotalMb.HasValue;
    }

    private readonly object _gate = new();
    private IntPtr _library;
    private InitDelegate? _init;
    private ShutdownDelegate? _shutdown;
    private GetCountDelegate? _getCount;
    private GetHandleDelegate? _getHandle;
    private GetNameDelegate? _getName;
    private GetTemperatureDelegate? _getTemperature;
    private GetPowerUsageDelegate? _getPowerUsage;
    private GetUtilizationDelegate? _getUtilization;
    private GetClockInfoDelegate? _getClockInfo;
    private GetMaxClockInfoDelegate? _getMaxClockInfo;
    private GetMemoryBusWidthDelegate? _getMemoryBusWidth;
    private GetMemoryInfoDelegate? _getMemoryInfo;
    private GetFieldValuesDelegate? _getFieldValues;
    private SetPowerLimitV2Delegate? _setPowerLimitV2;
    private SetPowerLimitDelegate? _setPowerLimit;
    private GetPowerManagementModeDelegate? _getPowerManagementMode;
    private GetPowerManagementLimitDelegate? _getPowerManagementLimit;
    private GetClocksThrottleReasonsDelegate? _getClocksThrottleReasons;
    private bool _initialized;
    private bool _disposed;
    private DateTime _nextAttemptUtc = DateTime.MinValue;

    internal bool TrySample(out NvmlSample sample) => TrySample(0, out sample);

    internal bool TrySample(int index, out NvmlSample sample)
    {
        sample = default;
        lock (_gate)
        {
            if (index < 0 || !EnsureInitialized() || _getHandle is null) return false;
            try
            {
                if (_getHandle((uint)index, out var device) != 0 || device == IntPtr.Zero) return false;
                var result = new NvmlSample();
                if (_getTemperature is not null && _getTemperature(device, NvmlTemperatureGpu, out uint temp) == 0 && temp is > 0 and < SensorPlausibility.MaxGpuTemperatureC)
                    result.TempC = temp;
                if (_getPowerUsage is not null && _getPowerUsage(device, out uint milliwatts) == 0)
                    result.PowerW = milliwatts / 1000.0;
                if (_getUtilization is not null && _getUtilization(device, out var utilization) == 0 && utilization.Gpu <= 100)
                    result.Usage = utilization.Gpu;
                if (_getClockInfo is not null)
                {
                    if (_getClockInfo(device, NvmlClockGraphics, out uint graphics) == 0 && graphics > 0)
                        result.ClockMhz = graphics;
                    if (_getClockInfo(device, NvmlClockMemory, out uint memoryClock) == 0 && memoryClock > 0)
                        result.MemClockMhz = memoryClock;
                }
                if (_getMaxClockInfo is not null &&
                    _getMaxClockInfo(device, NvmlClockMemory, out uint maxMemoryClock) == 0 && maxMemoryClock > 0)
                    result.MaxMemClockMhz = maxMemoryClock;
                if (_getMemoryBusWidth is not null && _getMemoryBusWidth(device, out uint busWidth) == 0 && busWidth > 0)
                    result.MemBusWidthBits = busWidth;
                if (_getMemoryInfo is not null && _getMemoryInfo(device, out var memory) == 0 && memory.Total > 0)
                {
                    result.MemTotalMb = memory.Total / (1024.0 * 1024.0);
                    result.MemUsedMb = memory.Used / (1024.0 * 1024.0);
                }
                if (_getFieldValues is not null)
                {
                    var field = new NvmlFieldValue { FieldId = NvmlFieldMemoryTemp };
                    if (_getFieldValues(device, 1, ref field) == 0 && TryNvmlTemperature(field, out double memTemp))
                        result.MemTempC = memTemp;
                }
                if (!result.HasAny) return false;
                sample = result;
                return true;
            }
            catch
            {
                InvalidateInitialized();
                return false;
            }
        }
    }

    /// <summary>Returns each NVML device ordinal and its reported adapter name, when available.</summary>
    internal bool TryGetDeviceNames(out List<string> names)
    {
        names = [];
        lock (_gate)
        {
            if (!EnsureInitialized() || _getCount is null || _getHandle is null || _getName is null) return false;
            try
            {
                if (_getCount(out uint count) != 0 || count is 0 or > 16) return false;
                var result = new List<string>((int)count);
                for (uint index = 0; index < count; index++)
                {
                    if (_getHandle(index, out var device) != 0 || device == IntPtr.Zero)
                    {
                        result.Add(string.Empty);
                        continue;
                    }
                    var buffer = new byte[128];
                    string name = string.Empty;
                    if (_getName(device, buffer, (uint)buffer.Length) == 0)
                        name = System.Text.Encoding.ASCII.GetString(buffer).TrimEnd('\0').Trim();
                    result.Add(name);
                }
                names = result;
                return true;
            }
            catch
            {
                InvalidateInitialized();
                return false;
            }
        }
    }

    internal bool TryGetThrottleReasons(int index, out ulong reasons)
    {
        reasons = 0;
        lock (_gate)
        {
            if (_disposed || index < 0 || !EnsureInitialized() || _getHandle is null || _getClocksThrottleReasons is null)
                return false;
            try
            {
                if (_getHandle((uint)index, out var device) != 0 || device == IntPtr.Zero) return false;
                return _getClocksThrottleReasons(device, out reasons) == 0;
            }
            catch
            {
                InvalidateInitialized();
                return false;
            }
        }
    }

    /// <summary>
    /// Read-only capability probe: the driver must answer either the power management mode
    /// or software requested limit query. Laptop drivers that expose only the enforced and
    /// default ceiling report NOT_SUPPORTED here and reject every limit write.
    /// </summary>
    internal bool TryProbePowerLimitSupport()
    {
        lock (_gate)
        {
            if (_disposed || !EnsureInitialized() || _getHandle is null) return false;
            try
            {
                if (_getHandle(0, out var device) != 0 || device == IntPtr.Zero) return false;
                if (_getPowerManagementMode is not null &&
                    _getPowerManagementMode(device, out int mode) == 0 && mode != 0) return true;
                if (_getPowerManagementLimit is not null &&
                    _getPowerManagementLimit(device, out _) == 0) return true;
                return false;
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// Sets the GPU power limit directly through NVML. nvidia-smi's -pl path aborts when
    /// the driver reports power.limit as N/A (some laptop drivers), while the v2 NVML call
    /// with the documented scope/version payload can still apply the limit.
    /// </summary>
    internal int TrySetPowerLimit(double watts, out int nvmlError)
    {
        nvmlError = 0;
        lock (_gate)
        {
            if (_disposed || !EnsureInitialized() || _getHandle is null)
            {
                nvmlError = 1;
                return 1;
            }
            try
            {
                if (_getHandle(0, out var device) != 0 || device == IntPtr.Zero)
                {
                    nvmlError = 1;
                    return 1;
                }
                uint milliwatts = (uint)Math.Round(Math.Clamp(watts, 0.0, 100000.0) * 1000.0);
                if (_setPowerLimitV2 is not null)
                {
                    var limit = new NvmlPowerLimitV2 { Version = 0x200000c, Scope = 0, LimitMw = milliwatts };
                    int result = _setPowerLimitV2(device, ref limit);
                    if (result == 0) return 0;
                    nvmlError = result;
                }
                if (_setPowerLimit is not null)
                {
                    int result = _setPowerLimit(device, milliwatts);
                    if (result == 0) return 0;
                    nvmlError = result;
                }
                return nvmlError == 0 ? 3 : nvmlError;
            }
            catch
            {
                nvmlError = 1;
                return 1;
            }
        }
    }

    private bool EnsureInitialized()
    {
        if (_disposed) return false;
        if (_initialized) return true;
        var now = DateTime.UtcNow;
        if (now < _nextAttemptUtc) return false;
        _nextAttemptUtc = now.AddSeconds(RetryDelaySeconds);
        try
        {
            string? path = ResolveLibraryPath();
            if (path is null) return false;
            if (!NativeLibrary.TryLoad(path, out var library)) return false;
            _library = library;
            _init = BindFirst<InitDelegate>(library, "nvmlInit_v2", "nvmlInit");
            _shutdown = BindFirst<ShutdownDelegate>(library, "nvmlShutdown");
            _getCount = BindFirst<GetCountDelegate>(library, "nvmlDeviceGetCount_v2", "nvmlDeviceGetCount");
            _getHandle = BindFirst<GetHandleDelegate>(library, "nvmlDeviceGetHandleByIndex_v2", "nvmlDeviceGetHandleByIndex");
            _getName = BindFirst<GetNameDelegate>(library, "nvmlDeviceGetName");
            _getTemperature = BindFirst<GetTemperatureDelegate>(library, "nvmlDeviceGetTemperature");
            _getPowerUsage = BindFirst<GetPowerUsageDelegate>(library, "nvmlDeviceGetPowerUsage");
            _getUtilization = BindFirst<GetUtilizationDelegate>(library, "nvmlDeviceGetUtilizationRates");
            _getClockInfo = BindFirst<GetClockInfoDelegate>(library, "nvmlDeviceGetClockInfo");
            _getMaxClockInfo = BindFirst<GetMaxClockInfoDelegate>(library, "nvmlDeviceGetMaxClockInfo");
            _getMemoryBusWidth = BindFirst<GetMemoryBusWidthDelegate>(library, "nvmlDeviceGetMemoryBusWidth");
            _getMemoryInfo = BindFirst<GetMemoryInfoDelegate>(library, "nvmlDeviceGetMemoryInfo");
            _getFieldValues = BindFirst<GetFieldValuesDelegate>(library, "nvmlDeviceGetFieldValues");
            _setPowerLimitV2 = BindFirst<SetPowerLimitV2Delegate>(library, "nvmlDeviceSetPowerManagementLimit_v2");
            _setPowerLimit = BindFirst<SetPowerLimitDelegate>(library, "nvmlDeviceSetPowerManagementLimit");
            _getPowerManagementMode = BindFirst<GetPowerManagementModeDelegate>(library, "nvmlDeviceGetPowerManagementMode");
            _getPowerManagementLimit = BindFirst<GetPowerManagementLimitDelegate>(library, "nvmlDeviceGetPowerManagementLimit");
            _getClocksThrottleReasons = BindFirst<GetClocksThrottleReasonsDelegate>(library, "nvmlDeviceGetCurrentClocksThrottleReasons");
            if (_init is null || _getHandle is null || _init() != 0)
            {
                ReleaseLibrary();
                return false;
            }
            _initialized = true;
            return true;
        }
        catch
        {
            ReleaseLibrary();
            return false;
        }
    }

    private void InvalidateInitialized()
    {
        ReleaseLibrary();
        _nextAttemptUtc = DateTime.UtcNow.AddSeconds(RetryDelaySeconds);
    }

    private static bool TryNvmlTemperature(NvmlFieldValue field, out double temperature)
    {
        temperature = 0;
        if (field.NvmlReturn != NvmlFieldReturnSuccess) return false;
        double? value = field.ValueType switch
        {
            NvmlValueTypeDouble => BitConverter.Int64BitsToDouble(unchecked((long)field.Value)),
            NvmlValueTypeUnsignedInt => (uint)field.Value,
            NvmlValueTypeUnsignedLongLong => field.Value,
            NvmlValueTypeSignedLongLong => unchecked((long)field.Value),
            NvmlValueTypeSignedInt => unchecked((int)(uint)field.Value),
            NvmlValueTypeUnsignedShort => (ushort)field.Value,
            _ => null,
        };
        if (value is not (> 0 and < SensorPlausibility.MaxGpuTemperatureC)) return false;
        temperature = value.Value;
        return true;
    }

    private static T? BindFirst<T>(IntPtr library, params string[] names) where T : Delegate
    {
        foreach (string name in names)
        {
            if (NativeLibrary.TryGetExport(library, name, out var address) && address != IntPtr.Zero)
                return Marshal.GetDelegateForFunctionPointer<T>(address);
        }
        return null;
    }

    private static string? ResolveLibraryPath()
    {
        string system = Path.Combine(Environment.SystemDirectory, "nvml.dll");
        if (File.Exists(system)) return system;
        // Never consult environment-controlled roots in this elevated process.
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            string candidate = Path.Combine(programFiles, "NVIDIA Corporation", "NVSMI", "nvml.dll");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private void ReleaseLibrary()
    {
        try
        {
            if (_initialized && _shutdown is not null) _shutdown();
        }
        catch { }
        _initialized = false;
        _init = null;
        _shutdown = null;
        _getCount = null;
        _getHandle = null;
        _getName = null;
        _getTemperature = null;
        _getPowerUsage = null;
        _getUtilization = null;
        _getClockInfo = null;
        _getMaxClockInfo = null;
        _getMemoryBusWidth = null;
        _getMemoryInfo = null;
        _getFieldValues = null;
        _setPowerLimitV2 = null;
        _setPowerLimit = null;
        _getPowerManagementMode = null;
        _getPowerManagementLimit = null;
        _getClocksThrottleReasons = null;
        if (_library != IntPtr.Zero)
        {
            try { NativeLibrary.Free(_library); } catch { }
            _library = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseLibrary();
        }
    }
}
