using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Oliver.Voice
{
    internal sealed class InputEndpoint : IDisposable
    {
        public const int FrameSamples = 320;
        private const int BufferSamples = FrameSamples * 8;
        private const uint DataDiscontinuity = 1;
        private const uint Silent = 2;
        private const uint ConvertToSpeechFormat = 0x80000000;
        private IAudioClient client;
        private IAudioCaptureClient capture;
        private IAudioEndpointVolume volumeControl;
        private short[] packet = new short[640];
        private readonly Queue<short> pending = new Queue<short>(BufferSamples);
        private readonly MicrophoneSignal signal = new MicrophoneSignal();
        private bool receivedFrame;
        private int discontinuities;
        private int noPacketFrames;
        public readonly string EndpointId;
        public readonly short[] Frame = new short[FrameSamples];
        public bool SpeechMode { get; private set; }
        public bool NoiseSuppression { get; private set; }
        public bool RawMode { get; private set; }
        public int Discontinuities { get { return Volatile.Read(ref discontinuities); } }
        public int NoPacketFrames { get { return Volatile.Read(ref noPacketFrames); } }

        public InputEndpoint(IAudioDevice device, bool loopback = false)
        {
            try
            {
                string id;
                try { device.GetId(out id); EndpointId = id ?? ""; }
                catch (COMException) { EndpointId = ""; }

                client = Activate(device);
                bool wantEffects = !loopback && SpeechCaptureEffects.UseCaptureEffects();
                if (wantEffects) SpeechMode = SpeechCaptureEffects.RequestSpeechMode(client);
                else if (!loopback) RawMode = SpeechCaptureEffects.RequestRawMode(client);
                try { Initialize(loopback); }
                catch (COMException)
                {
                    if (!SpeechMode && !RawMode) throw;
                    Marshal.ReleaseComObject(client);
                    client = null;
                    client = Activate(device);
                    SpeechMode = false;
                    RawMode = false;
                    Initialize(loopback);
                }
                object instance;
                var captureId = typeof(IAudioCaptureClient).GUID;
                client.GetService(ref captureId, out instance);
                capture = (IAudioCaptureClient)instance;
                if (!loopback)
                {
                    try
                    {
                        object endpointVolume;
                        var volumeId = typeof(IAudioEndpointVolume).GUID;
                        device.Activate(ref volumeId, 23, IntPtr.Zero, out endpointVolume);
                        volumeControl = (IAudioEndpointVolume)endpointVolume;
                    }
                    catch (COMException) { volumeControl = null; }
                }
                client.Start();
                NoiseSuppression = wantEffects && SpeechCaptureEffects.EnableNoiseSuppression(client);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public bool IsMuted()
        {
            if (volumeControl == null) return false;
            try
            {
                bool muted;
                volumeControl.GetMute(out muted);
                return muted;
            }
            catch (COMException) { return false; }
        }

        private static IAudioClient Activate(IAudioDevice device)
        {
            var clientId = typeof(IAudioClient).GUID;
            object instance;
            device.Activate(ref clientId, 23, IntPtr.Zero, out instance);
            return (IAudioClient)instance;
        }

        private void Initialize(bool loopback)
        {
            var format = PcmFormat.Speech();
            client.Initialize(0, ConvertToSpeechFormat | (loopback ? 0x20000u : 0u),
                1600000, 0, ref format, IntPtr.Zero);
        }

        public double ReadFrame()
        {
            uint available;
            capture.GetNextPacketSize(out available);
            bool sawPacket = available > 0;
            while (available > 0)
            {
                IntPtr data;
                uint frames, flags;
                ulong position, counter;
                capture.GetBuffer(out data, out frames, out flags, out position, out counter);
                try
                {
                    if ((flags & DataDiscontinuity) != 0) Interlocked.Increment(ref discontinuities);
                    int keep = (int)Math.Min(frames, (uint)BufferSamples);
                    bool silent = (flags & Silent) != 0;
                    if (!silent && keep > 0)
                    {
                        if (keep > packet.Length) packet = new short[keep];
                        Marshal.Copy(IntPtr.Add(data, checked((int)(frames - keep) * 2)), packet, 0, keep);
                    }
                    while (pending.Count > BufferSamples - keep) pending.Dequeue();
                    for (int i = 0; i < keep; i++) pending.Enqueue(silent ? (short)0 : packet[i]);
                }
                finally
                {
                    capture.ReleaseBuffer(frames);
                }
                capture.GetNextPacketSize(out available);
            }

            receivedFrame = pending.Count >= Frame.Length;
            if (!sawPacket && !receivedFrame) Interlocked.Increment(ref noPacketFrames);
            for (int i = 0; i < Frame.Length; i++)
                Frame[i] = pending.Count == 0 ? (short)0 : pending.Dequeue();
            return SignalEnergy(Frame);
        }

        public double ReadActivity()
        {
            var energy = ReadFrame();
            return receivedFrame ? signal.Activity(energy) : 0;
        }

        internal static double SignalEnergy(short[] frame)
        {
            long squares = 0, total = 0;
            foreach (var sample in frame) { total += sample; squares += sample * sample; }
            var mean = (double)total / frame.Length;
            return Math.Max(0, (double)squares / frame.Length - mean * mean);
        }

        public void Dispose()
        {
            if (client != null)
            {
                try { client.Stop(); }
                catch (COMException) { /* Windows may have removed the microphone. */ }
            }
            if (volumeControl != null) Marshal.ReleaseComObject(volumeControl);
            if (capture != null) Marshal.ReleaseComObject(capture);
            if (client != null) Marshal.ReleaseComObject(client);
            volumeControl = null;
            capture = null;
            client = null;
        }
    }
}
