using System;
using System.Runtime.InteropServices;

namespace Oliver.Voice
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class AudioDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioDeviceEnumerator
    {
        void EnumAudioEndpoints(int direction, uint state, out IAudioDeviceCollection collection);
        void GetDefaultAudioEndpoint(int direction, int role, out IAudioDevice device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IAudioDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IAudioDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioDevice
    {
        void Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        void OpenPropertyStore(uint flags, out IntPtr properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    internal struct PcmFormat
    {
        public ushort Tag, Channels;
        public uint SampleRate, BytesPerSecond;
        public ushort BlockAlign, BitsPerSample, ExtraSize;

        public static PcmFormat Speech()
        {
            return new PcmFormat
            {
                Tag = 1, Channels = 1, SampleRate = 16000, BytesPerSecond = 32000,
                BlockAlign = 2, BitsPerSample = 16,
            };
        }
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        void Initialize(int shareMode, uint flags, long duration, long periodicity, ref PcmFormat format, IntPtr session);
        void GetBufferSize(out uint frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        void GetMixFormat(out IntPtr format);
        void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr handle);
        void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AudioClientProperties
    {
        public uint Size;
        public int Offload;
        public int Category;
        public uint Options;
    }

    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient2
    {
        void _VtblGap1_12();
        void IsOffloadCapable(int category, out int capable);
        void SetClientProperties(ref AudioClientProperties properties);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AudioEffect
    {
        public Guid Id;
        public int Changeable, State;
    }

    [ComImport, Guid("4460B3AE-4B44-4527-8676-7548A8ACD260")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEffectsManager
    {
        void _VtblGap1_2();
        void GetAudioEffects(out IntPtr effects, out uint count);
        void SetAudioEffectState(Guid id, int state);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        void GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong counter);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint frames);
    }
}
