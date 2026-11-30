using System;
using System.Threading;

namespace Oliver.Voice
{
    internal sealed class LiveSpeechFrames
    {
        private const int Bytes = InputEndpoint.FrameSamples * 2;
        private const int Batch = 8;
        private readonly byte[] context = new byte[Bytes * Batch * 4];
        private readonly byte[] frame = new byte[Bytes];
        private readonly bool[] echoes = new bool[Batch];
        private readonly long[] ticks = new long[Batch];
        private readonly LocalWakeVerifier model;
        private int index = Batch;
        private string bits;

        internal LiveSpeechFrames(LocalWakeVerifier model) { this.model = model; }

        internal void Reset()
        {
            Array.Clear(context, 0, context.Length);
            index = Batch;
        }

        internal int Read(ICapturedFrameSource source, byte[] destination, CancellationToken stopping,
            out bool echo, out long timestamp, out bool speech)
        {
            echo = speech = false;
            timestamp = 0;
            int start = context.Length - Batch * Bytes;
            if (index == Batch)
            {
                Buffer.BlockCopy(context, Batch * Bytes, context, 0, start);
                for (int i = 0; i < Batch; i++)
                {
                    stopping.ThrowIfCancellationRequested();
                    if (source.ReadCapturedFrame(frame, out echoes[i], out ticks[i]) != Bytes) return 0;
                    if (echoes[i]) Array.Clear(frame, 0, Bytes);
                    Buffer.BlockCopy(frame, 0, context, start + i * Bytes, Bytes);
                }
                bits = model.SpeechFrames(context, stopping);
                index = 0;
            }
            Buffer.BlockCopy(context, start + index * Bytes, destination, 0, Bytes);
            echo = echoes[index];
            timestamp = ticks[index];
            speech = bits[(index * 20 + 10) / 32] == '1';
            index++;
            return Bytes;
        }
    }
}
