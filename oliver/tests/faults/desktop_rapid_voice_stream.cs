using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Oliver.Voice
{
    public static partial class DesktopConversationChecks
    {
        private static short[] SineSamples(int amplitude, int periodSamples)
        {
            var samples = new short[InputEndpoint.FrameSamples];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (short)(Math.Sin(2.0 * Math.PI * i / periodSamples) * amplitude);
            return samples;
        }

        private static short[][] Utterance(int tagId, int amplitude, int voicedFrames, int trailingSilentFrames)
        {
            var list = new List<short[]>();
            var quiet = new short[InputEndpoint.FrameSamples];
            for (int i = 0; i < 10; i++) list.Add(quiet);
            var tone = SineSamples(amplitude, 10 + tagId);
            for (int i = 0; i < voicedFrames; i++) list.Add((short[])tone.Clone());
            for (int i = 0; i < trailingSilentFrames; i++) list.Add(quiet);
            return list.ToArray();
        }

        private static BacklogStream BuildStream(params short[][][] segments)
        {
            var backlog = new AudioBacklog();
            var all = new List<short[]>();
            foreach (var seg in segments) all.AddRange(seg);
            return new BacklogStream(backlog, all);
        }

        private sealed class SlowTaggedSpeechModel : ILocalSpeechModel
        {
            private readonly int delayMs;
            private int calls;
            public SlowTaggedSpeechModel(int sttDelayMs) { delayMs = sttDelayMs; }
            public bool IsWorkerWarm { get { return calls > 0; } }
            public void PrepareWhileListening(CancellationToken stopping) { }
            public bool? Confirms(byte[] audio, CancellationToken stopping) { return false; }

            public bool? Addressed(byte[] audio, CancellationToken stopping, out string firstTurn)
            {
                firstTurn = null;
                WaitDelay(stopping);
                int period = DetectPeriod(audio);
                if (period == 11) return false;
                if (period == 12) { firstTurn = "open Calculator"; return true; }
                if (period == 17) return true;
                return false;
            }

            public string Transcribe(byte[] audio, CancellationToken stopping)
            {
                WaitDelay(stopping);
                switch (DetectPeriod(audio))
                {
                    case 13: return "open Notepad";
                    case 14: return "open Steam";
                    case 15: return "Oliver, open Brave";
                    case 16: return "stop listening";
                    case 18: return "one second";
                    case 19: return "open Calculator";
                    case 20: return "actually, open Notepad";
                    case 21: return "Opening open Calculator right now";
                    case 22: return "";
                    default: return null;
                }
            }

            private void WaitDelay(CancellationToken stopping)
            {
                Interlocked.Increment(ref calls);
                if (stopping.WaitHandle.WaitOne(delayMs)) stopping.ThrowIfCancellationRequested();
            }

            private static int DetectPeriod(byte[] audio)
            {
                int bestPeriod = 0;
                double bestScore = -1;
                int startByte = InputEndpoint.FrameSamples * 2 * 10;
                int checkSamples = Math.Min(InputEndpoint.FrameSamples * 6, (audio.Length - startByte) / 2);
                if (checkSamples <= 32) return 0;
                for (int period = 11; period <= 22; period++)
                {
                    double corr = 0;
                    for (int n = 0; n < checkSamples - period; n++)
                    {
                        double a = BitConverter.ToInt16(audio, startByte + n * 2);
                        double b = BitConverter.ToInt16(audio, startByte + (n + period) * 2);
                        corr += a * b;
                    }
                    if (corr > bestScore) { bestScore = corr; bestPeriod = period; }
                }
                return bestPeriod;
            }

            public void Dispose() { }
        }

        private sealed class ScriptedMicFactory
        {
            private readonly Queue<Func<Stream>> steps = new Queue<Func<Stream>>();
            public int Switches;
            public BacklogStream LastStream;

            public void EnqueueStream(BacklogStream stream)
            {
                steps.Enqueue(() => { Switches++; LastStream = stream; stream.StartFeed(); return stream; });
            }

            public void EnqueueDisconnectOnce()
            {
                steps.Enqueue(() => { Switches++; return new DisconnectedStream(); });
            }

            public Stream Create()
            {
                return steps.Count > 0 ? steps.Dequeue()() : new DisconnectedStream();
            }
        }

        private sealed class DisconnectedStream : Stream
        {
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return 1L << 30; } }
            public override long Position { get { return 0; } set { } }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) { return 0; }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }

        private sealed class BacklogStream : Stream, ICapturedFrameSource
        {
            private readonly AudioBacklog backlog;
            private readonly List<short[]> scripted;
            private readonly object gate = new object();
            private volatile bool closed;
            private bool feeding;

            public BacklogStream(AudioBacklog backlog, List<short[]> scripted = null)
            {
                this.backlog = backlog;
                this.scripted = scripted;
            }

            public bool HasLoopback { get { return scripted == null; } }
            public int QueuedFrames { get { lock (gate) return backlog.QueuedFrames; } }

            public void StartFeed()
            {
                if (scripted == null || feeding) return;
                feeding = true;
                Task.Factory.StartNew(() =>
                {
                    for (int index = 0; index < scripted.Count && !closed; index++)
                    {
                        var frame = scripted[index];
                        bool voiced = InputEndpoint.SignalEnergy(frame) > 400;
                        lock (gate)
                        {
                            while (!closed && backlog.QueuedFrames >= AudioBacklog.MaxFrames - 4)
                                Monitor.Wait(gate, 10);
                            backlog.Publish(frame, null, false, voiced, Stopwatch.GetTimestamp());
                            Monitor.PulseAll(gate);
                        }
                        if (index % 4 == 3) Thread.Sleep(1);
                    }
                    lock (gate) { closed = true; Monitor.PulseAll(gate); }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            public void DiscardBacklog()
            {
                lock (gate) { backlog.Clear(); Monitor.PulseAll(gate); }
            }

            public int ReadCapturedFrame(byte[] destination, out bool captureEcho, out long captureTicks)
            {
                lock (gate)
                {
                    while (!closed && !backlog.HasAvailable(0)) Monitor.Wait(gate);
                    if (backlog.TryDequeueFullFrame(destination, 0, out captureEcho, out captureTicks))
                        return destination.Length;
                    captureEcho = false;
                    captureTicks = 0;
                    return 0;
                }
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                lock (gate)
                {
                    while (!closed && !backlog.HasAvailable(0)) Monitor.Wait(gate);
                    return backlog.ReadBytes(buffer, offset, count, 0);
                }
            }

            protected override void Dispose(bool disposing)
            {
                lock (gate) { closed = true; backlog.Clear(); Monitor.PulseAll(gate); }
                base.Dispose(disposing);
            }

            public override bool CanRead { get { return !closed || QueuedFrames > 0; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return 1L << 30; } }
            public override long Position { get { return 0; } set { } }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }

        private sealed class OutcomeInterruptSpeech : IDesktopSpeech, IConversationInterruption
        {
            private readonly Queue<string> turns;
            private bool woke;
            public readonly AutoResetEvent OutcomeStarted = new AutoResetEvent(false);

            public OutcomeInterruptSpeech(string[] turns) { this.turns = new Queue<string>(turns); }
            public void OpenMicrophone(bool automatic = true) { }
            public void CloseInput() { }
            public bool HeardWake(CancellationToken stopping)
            {
                if (!woke) return woke = true;
                stopping.WaitHandle.WaitOne();
                stopping.ThrowIfCancellationRequested();
                return false;
            }
            public string ReadRequest(CancellationToken stopping) { return null; }
            public string CaptureInterruption(string speaking, Action onSpeech, Action cutOff, CancellationToken stopping)
            {
                if (turns.Count == 0) return null;
                var item = turns.Dequeue();
                if (item == "Wait, stop.")
                {
                    if (WaitHandle.WaitAny(new[] { OutcomeStarted, stopping.WaitHandle }, 1800) != 0)
                        throw new InvalidOperationException("Outcome readout never started.");
                    onSpeech();
                    cutOff();
                    return item;
                }
                onSpeech();
                return item;
            }
            public void Dispose() { OutcomeStarted.Dispose(); }
        }

        private sealed class BurstSpeech : IDesktopSpeech, IConversationInterruption
        {
            private readonly Queue<string> turns;
            private bool woke;
            public readonly AutoResetEvent Speaking = new AutoResetEvent(false);

            public BurstSpeech(string[] turns) { this.turns = new Queue<string>(turns); }
            public void OpenMicrophone(bool automatic = true) { }
            public void CloseInput() { }
            public bool HeardWake(CancellationToken stopping)
            {
                if (!woke) return woke = true;
                stopping.WaitHandle.WaitOne();
                stopping.ThrowIfCancellationRequested();
                return false;
            }
            public string ReadRequest(CancellationToken stopping) { return null; }
            public string CaptureInterruption(string speaking, Action onSpeech, Action cutOff, CancellationToken stopping)
            {
                if (turns.Count == 0) return null;
                if (WaitHandle.WaitAny(new[] { Speaking, stopping.WaitHandle }, 1800) != 0)
                    throw new InvalidOperationException("The fixture never started readout.");
                onSpeech();
                cutOff();
                return turns.Dequeue();
            }
            public void Dispose() { Speaking.Dispose(); }
        }
    }
}
