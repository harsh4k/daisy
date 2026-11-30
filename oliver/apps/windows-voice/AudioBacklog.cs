using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Oliver.Voice
{
    internal interface ICapturedFrameSource
    {
        bool HasLoopback { get; }
        int ReadCapturedFrame(byte[] destination, out bool captureEcho, out long captureTicks);
        void DiscardBacklog();
    }

    internal sealed class AudioBacklog
    {
        // 75 frames * 20 ms = 1,500 ms (48,000 PCM bytes), absorbing slow Whisper Base decodes
        // (~700-900 ms) while keeping total queued audio under 48 KiB.
        public const int MaxFrames = 75;
        private const int PreRollSilentFrames = 10;
        private const long MaxStaleMilliseconds = 3500;
        private readonly List<Entry> frames = new List<Entry>(MaxFrames);
        private readonly PlaybackEcho echo = new PlaybackEcho(attach: false);
        private bool currentEcho;
        private long currentTicks;
        private byte[] currentPcm;
        private int currentOffset;
        private int droppedSilent;
        private int droppedVoiced;

        private struct Entry
        {
            public byte[] Pcm;
            public bool Echo;
            public bool Voiced;
            public long CaptureTicks;
        }

        public int QueuedFrames { get { return frames.Count + (currentPcm != null ? 1 : 0); } }
        public int QueuedBytes { get { return QueuedFrames * InputEndpoint.FrameSamples * 2; } }
        public int DroppedSilentFrames { get { return droppedSilent; } }
        public int DroppedVoicedFrames { get { return droppedVoiced; } }

        public void Publish(short[] micSamples, short[] loopbackSamples, bool hasLoopback, bool voiced, long captureTicks)
        {
            var bytes = new byte[InputEndpoint.FrameSamples * 2];
            if (micSamples != null) Buffer.BlockCopy(micSamples, 0, bytes, 0, bytes.Length);
            bool isEcho = hasLoopback && loopbackSamples != null && echo.Matches(bytes, loopbackSamples);
            bool effectiveVoiced = voiced && !isEcho;
            if (frames.Count >= MaxFrames) EvictOne();
            frames.Add(new Entry
            {
                Pcm = bytes,
                Echo = isEcho,
                Voiced = effectiveVoiced,
                CaptureTicks = captureTicks > 0 ? captureTicks : Stopwatch.GetTimestamp(),
            });
        }

        private void EvictOne()
        {
            int firstVoiced = -1;
            for (int i = 0; i < frames.Count; i++)
            {
                if (frames[i].Voiced) { firstVoiced = i; break; }
            }
            // Drop leading non-speech frames beyond the 200 ms onset pre-roll first so speech onset survives.
            if (firstVoiced > PreRollSilentFrames || firstVoiced < 0)
            {
                frames.RemoveAt(0);
                droppedSilent++;
                return;
            }
            for (int i = firstVoiced + 1; i < frames.Count; i++)
            {
                if (!frames[i].Voiced)
                {
                    frames.RemoveAt(i);
                    droppedSilent++;
                    return;
                }
            }
            frames.RemoveAt(0);
            droppedVoiced++;
        }

        public void PruneExpired(long nowTicks)
        {
            if (nowTicks <= 0 || frames.Count == 0) return;
            long maxTicks = (long)(MaxStaleMilliseconds * (Stopwatch.Frequency / 1000.0));
            while (frames.Count > 0 && nowTicks - frames[0].CaptureTicks > maxTicks)
            {
                if (frames[0].Voiced) droppedVoiced++;
                else droppedSilent++;
                frames.RemoveAt(0);
            }
        }

        public bool HasAvailable(long nowTicks)
        {
            if (currentPcm != null) return true;
            PruneExpired(nowTicks);
            return frames.Count > 0;
        }

        public int ReadBytes(byte[] buffer, int offset, int count, long nowTicks)
        {
            if (currentPcm == null)
            {
                PruneExpired(nowTicks);
                if (frames.Count == 0) return 0;
                TakeNext();
            }
            int take = Math.Min(count, currentPcm.Length - currentOffset);
            Buffer.BlockCopy(currentPcm, currentOffset, buffer, offset, take);
            currentOffset += take;
            if (currentOffset == currentPcm.Length)
            {
                currentPcm = null;
                currentOffset = 0;
            }
            return take;
        }

        public bool TryDequeueFullFrame(byte[] destination, long nowTicks, out bool captureEcho, out long captureTicks)
        {
            captureEcho = false;
            captureTicks = 0;
            if (currentPcm != null && currentOffset == 0 && destination.Length == currentPcm.Length)
            {
                Buffer.BlockCopy(currentPcm, 0, destination, 0, destination.Length);
                captureEcho = currentEcho;
                captureTicks = currentTicks;
                currentPcm = null;
                return true;
            }
            if (currentPcm != null) return false;
            PruneExpired(nowTicks);
            if (frames.Count == 0) return false;
            var entry = frames[0];
            frames.RemoveAt(0);
            Buffer.BlockCopy(entry.Pcm, 0, destination, 0, destination.Length);
            captureEcho = entry.Echo;
            captureTicks = entry.CaptureTicks;
            return true;
        }

        private void TakeNext()
        {
            var entry = frames[0];
            frames.RemoveAt(0);
            currentPcm = entry.Pcm;
            currentEcho = entry.Echo;
            currentTicks = entry.CaptureTicks;
            currentOffset = 0;
        }

        public void Clear()
        {
            frames.Clear();
            currentPcm = null;
            currentOffset = 0;
            currentEcho = false;
            currentTicks = 0;
        }
    }
}
