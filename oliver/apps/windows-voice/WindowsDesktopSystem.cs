using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Oliver.Voice
{
    internal sealed class WindowsDesktopSystem : IDesktopSystem
    {
        public int? AdjustVolume(int level, bool relative, CancellationToken stopping)
        {
            return WithOutput<int?>(endpoint =>
            {
                stopping.ThrowIfCancellationRequested();
                var next = Level(Volume(endpoint), level, relative);
                endpoint.SetMasterVolumeLevelScalar(next / 100f, IntPtr.Zero);
                return Volume(endpoint);
            });
        }

        public bool Mute(bool mute, CancellationToken stopping)
        {
            return WithOutput<bool>(endpoint =>
            {
                stopping.ThrowIfCancellationRequested();
                endpoint.SetMute(mute, IntPtr.Zero);
                bool observed;
                endpoint.GetMute(out observed);
                return observed == mute;
            });
        }

        public int? AdjustBrightness(int level, bool relative, CancellationToken stopping)
        {
            return WindowsDisplayBrightness.Adjust(level, relative, stopping);
        }

        internal static int? ReadBrightness() { return WindowsDisplayBrightness.Read(); }
        internal static int? ReadVolume() { return WithOutput<int?>(endpoint => Volume(endpoint)); }

        internal static int Level(int current, int requested, bool relative)
        {
            return Math.Max(0, Math.Min(100, relative ? current + requested : requested));
        }

        public bool PowerOff(DesktopPowerAction action, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            if (action != DesktopPowerAction.Shutdown && action != DesktopPowerAction.Restart) return false;
            try
            {
                using (var process = Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "shutdown.exe"),
                    // A nonzero timeout implicitly forces applications to close.
                    Arguments = action == DesktopPowerAction.Restart ? "/r /t 0" : "/s /t 0",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                }))
                {
                    return process != null && process.WaitForExit(1500) && process.ExitCode == 0;
                }
            }
            catch (Win32Exception) { return false; }
        }

        private static int Volume(IAudioEndpointVolume endpoint)
        {
            float level;
            endpoint.GetMasterVolumeLevelScalar(out level);
            return (int)Math.Round(level * 100);
        }

        private static T WithOutput<T>(Func<IAudioEndpointVolume, T> read)
        {
            IAudioDeviceEnumerator enumerator = null;
            IAudioDevice device = null;
            object endpoint = null;
            try
            {
                enumerator = (IAudioDeviceEnumerator)new AudioDeviceEnumerator();
                enumerator.GetDefaultAudioEndpoint(0, 0, out device);
                var id = typeof(IAudioEndpointVolume).GUID;
                device.Activate(ref id, 23, IntPtr.Zero, out endpoint);
                return read((IAudioEndpointVolume)endpoint);
            }
            catch (COMException) { return default(T); }
            finally
            {
                if (endpoint != null) Marshal.ReleaseComObject(endpoint);
                if (device != null) Marshal.ReleaseComObject(device);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        void _VtblGap1_4();
        void SetMasterVolumeLevelScalar(float level, IntPtr context);
        void _VtblGap2_1();
        void GetMasterVolumeLevelScalar(out float level);
        void _VtblGap3_4();
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, IntPtr context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
