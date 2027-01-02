// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

public sealed record AudioEndpointCap(
    string AdapterName,
    string EndpointName,
    int Channels,
    int MaxBitsPerSample,
    int MaxSampleRateHz)
{
    public string FormatSummary()
    {
        if (MaxSampleRateHz <= 0) return string.Empty;
        string rate = MaxSampleRateHz % 1000 == 0
            ? $"{MaxSampleRateHz / 1000} kHz"
            : $"{MaxSampleRateHz / 1000.0:0.#} kHz";
        return MaxBitsPerSample > 0 ? $"{MaxBitsPerSample}-bit / {rate}" : rate;
    }

    public string FormatDetail()
    {
        string core = FormatSummary();
        if (string.IsNullOrEmpty(core)) return string.Empty;
        return Channels > 0 ? $"{core} · {Channels}ch" : core;
    }
}

public sealed record CameraCap(
    string Name,
    string SymbolicLink,
    int MaxWidth,
    int MaxHeight,
    double FpsAtMaxRes,
    double MaxFps)
{
    public string FormatSummary()
    {
        if (MaxWidth <= 0 || MaxHeight <= 0) return string.Empty;
        return FpsAtMaxRes >= 1
            ? $"{MaxWidth}×{MaxHeight} @ {Math.Round(FpsAtMaxRes):0} fps"
            : $"{MaxWidth}×{MaxHeight}";
    }

    public string FormatDetail()
    {
        string core = FormatSummary();
        if (string.IsNullOrEmpty(core)) return string.Empty;
        if (MaxFps >= FpsAtMaxRes + 1)
            return $"{core} (Max {Math.Round(MaxFps):0} fps)";
        return core;
    }
}

/// <summary>
/// Read-only capability probes for active WASAPI audio render endpoints (max bit depth /
/// sample rate) and Media Foundation video capture devices (max resolution / frame rate).
/// Neither probe opens a capture stream or activates camera LEDs.
/// </summary>
public static class MediaCapabilityReader
{
    // ── WASAPI Core Audio COM ────────────────────────────────────────────────

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint pcDevices);
        [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        [PreserveSig] int GetState(out int pdwState);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT { public ushort vt; public ushort r1, r2, r3; public IntPtr p1; public IntPtr p2; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WAVEFORMATEXTENSIBLE
    {
        public WAVEFORMATEX Format;
        public ushort wValidBitsPerSample;
        public uint dwChannelMask;
        public Guid SubFormat;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    private static readonly PROPERTYKEY PkeyDeviceFriendlyName = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
    private static readonly PROPERTYKEY PkeyDeviceInterfaceFriendlyName = new() { fmtid = new Guid("026e516e-b814-414b-83cd-856d6fef4822"), pid = 2 };
    private static readonly PROPERTYKEY PkeyAudioEngineDeviceFormat = new() { fmtid = new Guid("f19f064d-082c-4e27-bc73-6882a1bb8e4c"), pid = 0 };
    private static readonly Guid KsDataFormatSubtypePcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid IidIAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");

    private static string GetStringProp(IPropertyStore ps, PROPERTYKEY key)
    {
        if (ps.GetValue(ref key, out var pv) == 0 && pv.vt == 31 && pv.p1 != IntPtr.Zero)
        {
            string s = Marshal.PtrToStringUni(pv.p1) ?? string.Empty;
            PropVariantClear(ref pv);
            return s.Trim();
        }
        PropVariantClear(ref pv);
        return string.Empty;
    }

    public static List<AudioEndpointCap> ReadAudioEndpoints()
    {
        var results = new List<AudioEndpointCap>();
        if (AppEnvironment.IsSafeMode) return results;
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            // eRender = 0, DEVICE_STATE_ACTIVE = 1
            if (enumerator.EnumAudioEndpoints(0, 1, out var col) != 0 || col is null) return results;
            if (col.GetCount(out uint count) != 0) return results;

            uint[] probeRates = [768000, 384000, 192000, 96000, 88200, 48000, 44100];
            ushort[] probeBits = [32, 24, 16];

            for (uint i = 0; i < count; i++)
            {
                try
                {
                    if (col.Item(i, out var dev) != 0 || dev is null) continue;
                    if (dev.OpenPropertyStore(0, out var ps) != 0 || ps is null) continue;

                    string endpoint = GetStringProp(ps, PkeyDeviceFriendlyName);
                    string adapter = GetStringProp(ps, PkeyDeviceInterfaceFriendlyName);
                    if (string.IsNullOrWhiteSpace(adapter) && string.IsNullOrWhiteSpace(endpoint)) continue;

                    uint curRate = 0;
                    ushort curBits = 0, curCh = 0;
                    var fk = PkeyAudioEngineDeviceFormat;
                    if (ps.GetValue(ref fk, out var pv) == 0 && pv.vt == 65 && pv.p2 != IntPtr.Zero)
                    {
                        var wfx = Marshal.PtrToStructure<WAVEFORMATEX>(pv.p2);
                        curRate = wfx.nSamplesPerSec;
                        curBits = wfx.wBitsPerSample;
                        curCh = wfx.nChannels;
                    }
                    PropVariantClear(ref pv);

                    uint maxRate = curRate;
                    ushort maxBits = curBits;
                    var iid = IidIAudioClient;
                    if (dev.Activate(ref iid, 1, IntPtr.Zero, out var obj) == 0 && obj is IAudioClient ac)
                    {
                        ushort ch = curCh > 0 ? curCh : (ushort)2;
                        int sz = Marshal.SizeOf<WAVEFORMATEXTENSIBLE>();
                        IntPtr ptr = Marshal.AllocHGlobal(sz);
                        try
                        {
                            foreach (uint r in probeRates)
                            {
                                if (r < maxRate) break;
                                bool found = false;
                                foreach (ushort b in probeBits)
                                {
                                    if (r == maxRate && b <= maxBits) break;
                                    var fmt = new WAVEFORMATEXTENSIBLE
                                    {
                                        Format = new WAVEFORMATEX
                                        {
                                            wFormatTag = 0xFFFE,
                                            nChannels = ch,
                                            nSamplesPerSec = r,
                                            wBitsPerSample = b,
                                            nBlockAlign = (ushort)(ch * (b / 8)),
                                            nAvgBytesPerSec = r * (uint)(ch * (b / 8)),
                                            cbSize = 22,
                                        },
                                        wValidBitsPerSample = b,
                                        dwChannelMask = ch == 2 ? 3u : 0u,
                                        SubFormat = KsDataFormatSubtypePcm,
                                    };
                                    Marshal.StructureToPtr(fmt, ptr, false);
                                    int hr = ac.IsFormatSupported(1, ptr, out IntPtr closest);
                                    if (closest != IntPtr.Zero) Marshal.FreeCoTaskMem(closest);
                                    if (hr == 0)
                                    {
                                        maxRate = r;
                                        maxBits = b;
                                        found = true;
                                        break;
                                    }
                                }
                                if (found) break;
                            }
                        }
                        finally { Marshal.FreeHGlobal(ptr); }
                    }

                    results.Add(new AudioEndpointCap(adapter, endpoint, curCh > 0 ? curCh : 2, maxBits, (int)maxRate));
                }
                catch { }
            }
        }
        catch { }
        return results;
    }

    // ── Media Foundation Video Capture Capabilities ──────────────────────────

    private static readonly Guid MfDevSourceAttrSourceType = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
    private static readonly Guid MfDevSourceAttrSourceTypeVidCap = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
    private static readonly Guid MfDevSourceAttrFriendlyName = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
    private static readonly Guid MfDevSourceAttrVidCapSymLink = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");
    private static readonly Guid MfMtFrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MfMtFrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint dwFlags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out IMFAttributes ppMFAttributes, uint cInitialSize);
    [DllImport("mf.dll")] private static extern int MFEnumDeviceSources(IMFAttributes pAttributes, out IntPtr pppSourceActivate, out uint pcSourceActivate);
    [DllImport("mf.dll")] private static extern int MFCreateDeviceSource(IMFAttributes pAttributes, out IMFMediaSource ppSource);

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFAttributes
    {
        [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
        [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
        [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr Value, out bool pbResult);
        [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
        [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] out string ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob(ref Guid guidKey, byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        [PreserveSig] int SetItem(ref Guid guidKey, IntPtr Value);
        [PreserveSig] int DeleteItem(ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
        [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
    }

    [ComImport, Guid("279a808d-aec7-40c8-9c6b-a6b492c78a66"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaSource
    {
        [PreserveSig] int GetEvent(uint dwFlags, out IntPtr ppEvent);
        [PreserveSig] int BeginGetEvent(IntPtr pCallback, IntPtr punkState);
        [PreserveSig] int EndGetEvent(IntPtr pResult, out IntPtr ppEvent);
        [PreserveSig] int QueueEvent(uint met, ref Guid guidExtendedType, int hrStatus, IntPtr pvValue);
        [PreserveSig] int GetCharacteristics(out uint pdwCharacteristics);
        [PreserveSig] int CreatePresentationDescriptor(out IMFPresentationDescriptor ppPresentationDescriptor);
        [PreserveSig] int Start(IMFPresentationDescriptor pPresentationDescriptor, IntPtr pguidTimeFormat, IntPtr pvarStartPosition);
        [PreserveSig] int Stop();
        [PreserveSig] int Pause();
        [PreserveSig] int Shutdown();
    }

    [ComImport, Guid("03cb2711-24d7-4db6-a17f-f3a7a479a536"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFPresentationDescriptor
    {
        [PreserveSig] int _0(); [PreserveSig] int _1(); [PreserveSig] int _2(); [PreserveSig] int _3(); [PreserveSig] int _4();
        [PreserveSig] int _5(); [PreserveSig] int _6(); [PreserveSig] int _7(); [PreserveSig] int _8(); [PreserveSig] int _9();
        [PreserveSig] int _10(); [PreserveSig] int _11(); [PreserveSig] int _12(); [PreserveSig] int _13(); [PreserveSig] int _14();
        [PreserveSig] int _15(); [PreserveSig] int _16(); [PreserveSig] int _17(); [PreserveSig] int _18(); [PreserveSig] int _19();
        [PreserveSig] int _20(); [PreserveSig] int _21(); [PreserveSig] int _22(); [PreserveSig] int _23(); [PreserveSig] int _24();
        [PreserveSig] int _25(); [PreserveSig] int _26(); [PreserveSig] int _27(); [PreserveSig] int _28(); [PreserveSig] int _29();
        [PreserveSig] int GetStreamDescriptorCount(out uint pdwDescriptorCount);
        [PreserveSig] int GetStreamDescriptorByIndex(uint dwIndex, out bool pfSelected, out IMFStreamDescriptor ppDescriptor);
    }

    [ComImport, Guid("56c03d9c-9dbb-45f5-ab4b-d80f47c05938"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFStreamDescriptor
    {
        [PreserveSig] int _0(); [PreserveSig] int _1(); [PreserveSig] int _2(); [PreserveSig] int _3(); [PreserveSig] int _4();
        [PreserveSig] int _5(); [PreserveSig] int _6(); [PreserveSig] int _7(); [PreserveSig] int _8(); [PreserveSig] int _9();
        [PreserveSig] int _10(); [PreserveSig] int _11(); [PreserveSig] int _12(); [PreserveSig] int _13(); [PreserveSig] int _14();
        [PreserveSig] int _15(); [PreserveSig] int _16(); [PreserveSig] int _17(); [PreserveSig] int _18(); [PreserveSig] int _19();
        [PreserveSig] int _20(); [PreserveSig] int _21(); [PreserveSig] int _22(); [PreserveSig] int _23(); [PreserveSig] int _24();
        [PreserveSig] int _25(); [PreserveSig] int _26(); [PreserveSig] int _27(); [PreserveSig] int _28(); [PreserveSig] int _29();
        [PreserveSig] int GetStreamIdentifier(out uint pdwStreamIdentifier);
        [PreserveSig] int GetMediaTypeHandler(out IMFMediaTypeHandler ppMediaTypeHandler);
    }

    [ComImport, Guid("e93dcf6c-4b07-4e1e-8123-aa16ed6eadf5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaTypeHandler
    {
        [PreserveSig] int IsMediaTypeSupported(IntPtr pMediaType, out IntPtr ppMediaType);
        [PreserveSig] int GetMediaTypeCount(out uint pdwTypeCount);
        [PreserveSig] int GetMediaTypeByIndex(uint dwIndex, out IMFAttributes ppType);
    }

    public static List<CameraCap> ReadCameras()
    {
        var results = new List<CameraCap>();
        if (AppEnvironment.IsSafeMode) return results;
        bool started = false;
        try
        {
            if (MFStartup(0x00020070, 1) != 0) return results; // MF_VERSION, MFSTARTUP_LITE
            started = true;
            if (MFCreateAttributes(out var attr, 1) != 0 || attr is null) return results;
            var stKey = MfDevSourceAttrSourceType;
            var vidVal = MfDevSourceAttrSourceTypeVidCap;
            attr.SetGUID(ref stKey, ref vidVal);
            if (MFEnumDeviceSources(attr, out IntPtr ppAct, out uint count) != 0 || ppAct == IntPtr.Zero) return results;

            try
            {
                var fnKey = MfDevSourceAttrFriendlyName;
                var slKey = MfDevSourceAttrVidCapSymLink;
                var fsKey = MfMtFrameSize;
                var frKey = MfMtFrameRate;

                for (uint i = 0; i < count; i++)
                {
                    IntPtr pUnk = Marshal.ReadIntPtr(ppAct, (int)(i * IntPtr.Size));
                    if (pUnk == IntPtr.Zero) continue;
                    string name = string.Empty, link = string.Empty;
                    try
                    {
                        var a = (IMFAttributes)Marshal.GetObjectForIUnknown(pUnk);
                        a.GetAllocatedString(ref fnKey, out name, out _);
                        a.GetAllocatedString(ref slKey, out link, out _);
                    }
                    finally { Marshal.Release(pUnk); }

                    name = (name ?? string.Empty).Trim();
                    link = (link ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    int maxW = 0, maxH = 0;
                    double maxFps = 0, fpsAtMax = 0;
                    if (!string.IsNullOrWhiteSpace(link) &&
                        MFCreateAttributes(out var srcAttr, 2) == 0 && srcAttr is not null)
                    {
                        srcAttr.SetGUID(ref stKey, ref vidVal);
                        srcAttr.SetString(ref slKey, link);
                        if (MFCreateDeviceSource(srcAttr, out var src) == 0 && src is not null)
                        {
                            try
                            {
                                if (src.CreatePresentationDescriptor(out var pd) == 0 && pd is not null &&
                                    pd.GetStreamDescriptorCount(out uint sc) == 0)
                                {
                                    for (uint s = 0; s < sc; s++)
                                    {
                                        if (pd.GetStreamDescriptorByIndex(s, out _, out var sd) != 0 || sd is null) continue;
                                        if (sd.GetMediaTypeHandler(out var mth) != 0 || mth is null) continue;
                                        if (mth.GetMediaTypeCount(out uint tc) != 0) continue;
                                        for (uint t = 0; t < tc; t++)
                                        {
                                            if (mth.GetMediaTypeByIndex(t, out var mt) != 0 || mt is null) continue;
                                            if (mt.GetUINT64(ref fsKey, out ulong fs) != 0) continue;
                                            int w = (int)(fs >> 32);
                                            int h = (int)(fs & 0xFFFFFFFF);
                                            if (w <= 0 || h <= 0) continue;
                                            double fps = 0;
                                            if (mt.GetUINT64(ref frKey, out ulong fr) == 0)
                                            {
                                                uint num = (uint)(fr >> 32);
                                                uint den = (uint)(fr & 0xFFFFFFFF);
                                                if (den > 0) fps = (double)num / den;
                                            }
                                            long pixels = (long)w * h;
                                            long bestPixels = (long)maxW * maxH;
                                            if (pixels > bestPixels || (pixels == bestPixels && fps > fpsAtMax))
                                            {
                                                maxW = w;
                                                maxH = h;
                                                fpsAtMax = fps;
                                            }
                                            if (fps > maxFps) maxFps = fps;
                                        }
                                    }
                                }
                            }
                            finally { src.Shutdown(); }
                        }
                    }

                    results.Add(new CameraCap(name, link, maxW, maxH, fpsAtMax, maxFps));
                }
            }
            finally { Marshal.FreeCoTaskMem(ppAct); }
        }
        catch { }
        finally
        {
            if (started)
            {
                try { MFShutdown(); } catch { }
            }
        }
        return results;
    }
}
