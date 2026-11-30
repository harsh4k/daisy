using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Oliver.Voice
{
    public static class VoiceTelemetry
    {
        private const int MaxSamplesPerMetric = 256;
        private const int MaxEvents = 512;
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, List<double>> Samples =
            new Dictionary<string, List<double>>(StringComparer.Ordinal);
        private static readonly Queue<VoiceEvent> Events = new Queue<VoiceEvent>(MaxEvents);

        internal struct VoiceEvent
        {
            public long TimestampTicks;
            public string Stage;
            public string Outcome;
        }

        public static long NowTicks()
        {
            return Stopwatch.GetTimestamp();
        }

        public static double ElapsedMilliseconds(long startTicks, long endTicks = 0)
        {
            if (startTicks <= 0) return 0;
            long finish = endTicks > 0 ? endTicks : Stopwatch.GetTimestamp();
            return Math.Max(0, (finish - startTicks) * 1000.0 / Stopwatch.Frequency);
        }

        public static void Mark(string stage, string outcome = "")
        {
            if (string.IsNullOrEmpty(stage)) return;
            VoiceDiagnostics.Event(stage, outcome);
            lock (Gate)
            {
                if (Events.Count == MaxEvents) Events.Dequeue();
                Events.Enqueue(new VoiceEvent
                {
                    TimestampTicks = Stopwatch.GetTimestamp(),
                    Stage = stage,
                    Outcome = outcome ?? "",
                });
            }
        }

        public static void RecordSpan(string metric, long startTicks, long endTicks = 0)
        {
            if (startTicks <= 0) return;
            RecordMilliseconds(metric, ElapsedMilliseconds(startTicks, endTicks));
        }

        public static void RecordMilliseconds(string metric, double milliseconds)
        {
            if (string.IsNullOrEmpty(metric) || double.IsNaN(milliseconds) || milliseconds < 0) return;
            VoiceDiagnostics.Number(metric, milliseconds);
            lock (Gate)
            {
                List<double> list;
                if (!Samples.TryGetValue(metric, out list))
                {
                    list = new List<double>();
                    Samples[metric] = list;
                }
                if (list.Count == MaxSamplesPerMetric) list.RemoveAt(0);
                list.Add(milliseconds);
            }
        }

        public static int Count(string metric)
        {
            lock (Gate)
            {
                List<double> list;
                return Samples.TryGetValue(metric, out list) ? list.Count : 0;
            }
        }

        public static double MedianMilliseconds(string metric)
        {
            return PercentileMilliseconds(metric, 0.50);
        }

        public static double P95Milliseconds(string metric)
        {
            return PercentileMilliseconds(metric, 0.95);
        }

        public static double PercentileMilliseconds(string metric, double percentile)
        {
            double[] copy;
            lock (Gate)
            {
                List<double> list;
                if (!Samples.TryGetValue(metric, out list) || list.Count == 0) return 0;
                copy = list.ToArray();
            }
            Array.Sort(copy);
            double clamped = Math.Max(0, Math.Min(1, percentile));
            int index = (int)Math.Ceiling(clamped * copy.Length) - 1;
            if (index < 0) index = 0;
            if (index >= copy.Length) index = copy.Length - 1;
            return Math.Round(copy[index], 2);
        }

        public static int EventCount(string stage, string outcome = null)
        {
            lock (Gate)
            {
                int matches = 0;
                foreach (var item in Events)
                {
                    if (item.Stage == stage && (outcome == null || item.Outcome == outcome)) matches++;
                }
                return matches;
            }
        }

        public static void Reset()
        {
            lock (Gate)
            {
                Samples.Clear();
                Events.Clear();
            }
        }
    }
}
