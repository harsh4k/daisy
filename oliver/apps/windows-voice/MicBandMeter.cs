using System;
using System.Diagnostics;

namespace Oliver.Voice
{
    internal sealed class MicBandMeter
    {
        private const int BandCount = 7;
        private const int SampleRate = 16000;
        private const int EmitIntervalMs = 75;
        private static readonly double[] Frequencies = { 180, 360, 650, 1100, 1800, 2800, 4200 };
        private static readonly double[] Coeffs = BuildCoeffs();
        private readonly double[] floor = new double[BandCount];
        private readonly double[] smooth = new double[BandCount];
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long nextEmitMs;
        private bool sentZero = true;

        private static double[] BuildCoeffs()
        {
            var c = new double[BandCount];
            for (int i = 0; i < BandCount; i++)
                c[i] = 2.0 * Math.Cos(2.0 * Math.PI * Frequencies[i] / SampleRate);
            return c;
        }

        public void Reset()
        {
            Array.Clear(smooth, 0, smooth.Length);
            sentZero = true;
            nextEmitMs = 0;
        }

        public string Measure(byte[] pcmFrame, bool emitNow, bool muted = false)
        {
            if (muted || pcmFrame == null || pcmFrame.Length < InputEndpoint.FrameSamples * 2)
            {
                Array.Clear(smooth, 0, smooth.Length);
                if (!emitNow || sentZero) return null;
                sentZero = true;
                nextEmitMs = clock.ElapsedMilliseconds + EmitIntervalMs;
                return "0,0,0,0,0,0,0";
            }

            int n = InputEndpoint.FrameSamples;
            var bands = new int[BandCount];
            bool anyActive = false;
            for (int b = 0; b < BandCount; b++)
            {
                double coeff = Coeffs[b];
                double s0 = 0, s1 = 0, s2 = 0;
                for (int i = 0; i < n; i++)
                {
                    double sample = BitConverter.ToInt16(pcmFrame, i * 2) / 32768.0;
                    s0 = sample + coeff * s1 - s2;
                    s2 = s1;
                    s1 = s0;
                }
                double power = Math.Max(0, s1 * s1 + s2 * s2 - coeff * s1 * s2);
                double mag = Math.Sqrt(power) / (n * 0.5);
                if (floor[b] <= 0) floor[b] = mag;
                else if (mag < floor[b] * 2.2)
                    floor[b] = Math.Min(0.08, floor[b] * 0.94 + mag * 0.06);

                double excess = Math.Max(0, mag - floor[b] * 1.45);
                double norm = excess <= 0 ? 0 : Math.Min(1.0, Math.Log(1.0 + excess * 42.0) / Math.Log(1.0 + 4.5));
                smooth[b] = norm > smooth[b] ? smooth[b] * 0.25 + norm * 0.75 : smooth[b] * 0.55 + norm * 0.45;
                int level = (int)Math.Round(smooth[b] * 9.0);
                if (level < 0) level = 0;
                if (level > 9) level = 9;
                bands[b] = level;
                if (level > 0) anyActive = true;
            }

            if (!emitNow) return null;
            long now = clock.ElapsedMilliseconds;
            if (now < nextEmitMs) return null;
            if (!anyActive && sentZero) return null;
            nextEmitMs = now + EmitIntervalMs;
            sentZero = !anyActive;
            return string.Join(",", bands);
        }
    }
}
