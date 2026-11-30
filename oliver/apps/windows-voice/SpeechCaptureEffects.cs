using System;
using System.Runtime.InteropServices;

namespace Oliver.Voice
{
    internal static class SpeechCaptureEffects
    {
        private const int SpeechCategory = 9;
        private const int RawStreamOption = 1;
        private const int EffectOn = 1;
        private static readonly Guid NoiseSuppression = new Guid("6f64adbf-8211-11e2-8c70-2c27d7f001fa");
        private static readonly Guid DeepNoiseSuppression = new Guid("6f64add0-8211-11e2-8c70-2c27d7f001fa");

        public static bool UseCaptureEffects()
        {
            return string.Equals(Environment.GetEnvironmentVariable("OLIVER_CAPTURE_EFFECTS"), "1", StringComparison.Ordinal);
        }

        public static bool RequestRawMode(IAudioClient client)
        {
            var speech = client as IAudioClient2;
            if (speech == null) return false;
            var properties = new AudioClientProperties
            {
                Size = (uint)Marshal.SizeOf(typeof(AudioClientProperties)),
                Category = 0,
                Options = RawStreamOption,
            };
            try { speech.SetClientProperties(ref properties); return true; }
            catch (COMException) { return false; }
        }

        public static bool RequestSpeechMode(IAudioClient client)
        {
            var speech = client as IAudioClient2;
            if (speech == null) return false;
            var properties = new AudioClientProperties
            {
                Size = (uint)Marshal.SizeOf(typeof(AudioClientProperties)),
                Category = SpeechCategory,
            };
            try { speech.SetClientProperties(ref properties); return true; }
            catch (COMException) { return false; }
        }

        public static bool EnableNoiseSuppression(IAudioClient client)
        {
            object service = null;
            IntPtr effects = IntPtr.Zero;
            try
            {
                var id = typeof(IAudioEffectsManager).GUID;
                client.GetService(ref id, out service);
                var manager = (IAudioEffectsManager)service;
                uint count;
                manager.GetAudioEffects(out effects, out count);
                if (effects == IntPtr.Zero) return false;
                var size = Marshal.SizeOf(typeof(AudioEffect));
                var available = Guid.Empty;
                for (int index = 0; index < count; index++)
                {
                    var effect = (AudioEffect)Marshal.PtrToStructure(IntPtr.Add(effects, index * size), typeof(AudioEffect));
                    if (effect.Id != NoiseSuppression && effect.Id != DeepNoiseSuppression) continue;
                    if (effect.State == EffectOn) return true;
                    if (effect.Changeable != 0 && (available == Guid.Empty || effect.Id == NoiseSuppression))
                        available = effect.Id;
                }
                if (available == Guid.Empty) return false;
                manager.SetAudioEffectState(available, EffectOn);
                return true;
            }
            catch (COMException) { return false; }
            finally
            {
                if (effects != IntPtr.Zero) Marshal.FreeCoTaskMem(effects);
                if (service != null) Marshal.ReleaseComObject(service);
            }
        }
    }
}
