using System;
using System.Runtime.InteropServices;

namespace Oliver.Voice
{
    internal sealed class PlaybackEcho : IDisposable
    {
        private const int Downsample = 8;
        private const int FrameBins = InputEndpoint.FrameSamples / Downsample;
        private readonly double[] reference = new double[FrameBins * 10];
        private readonly double[] input = new double[FrameBins];
        private int used;
        private InputEndpoint endpoint;

        public bool Available { get { return endpoint != null; } }

        public PlaybackEcho(bool attach = true)
        {
            if (!attach) return;
            IAudioDeviceEnumerator enumerator = null;
            IAudioDevice output = null;
            try
            {
                enumerator = (IAudioDeviceEnumerator)new AudioDeviceEnumerator();
                enumerator.GetDefaultAudioEndpoint(0, 0, out output);
                endpoint = new InputEndpoint(output, loopback: true);
            }
            catch (COMException) { /* Some render endpoints cannot provide a loopback stream. */ }
            finally
            {
                if (output != null) Marshal.ReleaseComObject(output);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        public bool IsEcho(byte[] microphone)
        {
            if (endpoint == null) return false;
            try { endpoint.ReadFrame(); }
            catch (COMException)
            {
                Dispose();
                return false;
            }
            return Matches(microphone, endpoint.Frame);
        }

        internal bool Matches(byte[] microphone, short[] playback)
        {
            Array.Copy(reference, FrameBins, reference, 0, reference.Length - FrameBins);
            used = Math.Min(reference.Length, used + FrameBins);
            double inputEnergy = 0;
            for (int bin = 0; bin < FrameBins; bin++)
            {
                int output = 0, voice = 0;
                for (int index = bin * Downsample; index < (bin + 1) * Downsample; index++)
                {
                    output += playback[index];
                    voice += (short)(microphone[index * 2] | microphone[index * 2 + 1] << 8);
                }
                reference[reference.Length - FrameBins + bin] = output / (double)Downsample;
                input[bin] = voice / (double)Downsample;
                inputEnergy += input[bin] * input[bin];
            }
            if (inputEnergy < 30 * 30 * FrameBins) return false;
            for (int start = reference.Length - used; start <= reference.Length - FrameBins; start++)
            {
                double overlap = 0, energy = 0;
                for (int bin = 0; bin < FrameBins; bin++)
                {
                    double sample = reference[start + bin];
                    overlap += input[bin] * sample;
                    energy += sample * sample;
                }
                if (energy > 12 * 12 * FrameBins && overlap * overlap > .46 * inputEnergy * energy)
                    return true;
            }
            return false;
        }

        public void Dispose()
        {
            var active = endpoint;
            endpoint = null;
            if (active != null) active.Dispose();
        }
    }
}

