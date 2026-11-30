using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Oliver.Voice
{
    internal sealed class AutomaticMicrophone : Stream, ICapturedFrameSource
    {
        private const int FrameMs = 20;
        private const int RescanMs = 1000;
        // System.Speech requires a length before it will accept a live PCM stream.
        private const long AdvertisedLength = 1L << 40;
        private readonly AudioBacklog backlog = new AudioBacklog();
        private readonly TaskCompletionSource<bool> initialized = new TaskCompletionSource<bool>();
        private readonly Thread pump;
        private readonly object gate = new object();
        private long position;
        private volatile bool stopped;
        private int activeInputs;
        private int mutedInputs;
        private int routeChanges;
        private int discontinuities;
        private int noPacketFrames;
        private long holdRouteUntil;
        private volatile bool hasLoopback;
        private volatile string selectedEndpoint = "";
        private volatile string defaultEndpoint = "";

        public AutomaticMicrophone()
        {
            pump = new Thread(Pump) { IsBackground = true, Name = "Oliver microphone inputs" };
            pump.SetApartmentState(ApartmentState.STA);
            pump.Start();
            try
            {
                if (!initialized.Task.Wait(TimeSpan.FromSeconds(3)))
                    throw new InvalidOperationException("Windows microphone discovery timed out.");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public int ActiveInputs { get { return Volatile.Read(ref activeInputs); } }
        public int MutedInputs { get { return Volatile.Read(ref mutedInputs); } }
        public int RouteChanges { get { return Volatile.Read(ref routeChanges); } }
        public int Discontinuities { get { return Volatile.Read(ref discontinuities); } }
        public int NoPacketFrames { get { return Volatile.Read(ref noPacketFrames); } }
        public bool HasLoopback { get { return hasLoopback; } }
        public string SelectedEndpoint { get { return selectedEndpoint; } }
        public string DefaultEndpoint { get { return defaultEndpoint; } }
        public int QueuedBytes { get { lock (gate) return backlog.QueuedBytes; } }

        internal void HoldCurrentRoute()
        {
            // A live utterance can contain pauses longer than the endpoint's activity hold.
            Interlocked.Exchange(ref holdRouteUntil, Stopwatch.GetTimestamp() + Stopwatch.Frequency);
        }

        internal static string ShortEndpoint(string endpointId)
        {
            return AudioDeviceDiscovery.ShortEndpoint(endpointId);
        }

        public void DiscardBacklog()
        {
            lock (gate)
            {
                backlog.Clear();
                Monitor.PulseAll(gate);
            }
        }

        public int ReadCapturedFrame(byte[] destination, out bool captureEcho, out long captureTicks)
        {
            if (destination == null || destination.Length != InputEndpoint.FrameSamples * 2)
                throw new ArgumentException("Expected one 20 ms speech frame.");
            lock (gate)
            {
                while (!stopped && !backlog.HasAvailable(Stopwatch.GetTimestamp())) Monitor.Wait(gate);
                if (stopped)
                {
                    captureEcho = false;
                    captureTicks = 0;
                    return 0;
                }
                if (backlog.TryDequeueFullFrame(destination, Stopwatch.GetTimestamp(), out captureEcho, out captureTicks))
                {
                    Interlocked.Add(ref position, destination.Length);
                    return destination.Length;
                }
            }
            captureEcho = false;
            captureTicks = Stopwatch.GetTimestamp();
            return Read(destination, 0, destination.Length);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (offset < 0 || count < 0 || offset > buffer.Length - count)
                throw new ArgumentOutOfRangeException("count");
            if (count == 0) return 0;
            lock (gate)
            {
                int received = 0;
                while (received < count)
                {
                    while (!stopped && !backlog.HasAvailable(Stopwatch.GetTimestamp())) Monitor.Wait(gate);
                    if (stopped) break;
                    received += backlog.ReadBytes(buffer, offset + received, count - received, Stopwatch.GetTimestamp());
                }
                Interlocked.Add(ref position, received);
                return received;
            }
        }

        private void Publish(short[] samples, short[] renderSamples, bool loopbackActive, bool voiced, long captureTicks)
        {
            lock (gate)
            {
                backlog.Publish(samples, renderSamples, loopbackActive, voiced, captureTicks);
                Monitor.PulseAll(gate);
            }
        }

        private void Pump()
        {
            IAudioDeviceEnumerator enumerator = null;
            InputEndpoint loopback = null;
            string loopbackId = null;
            var inputs = new Dictionary<string, InputEndpoint>(StringComparer.OrdinalIgnoreCase);
            var failed = new List<string>();
            try
            {
                enumerator = (IAudioDeviceEnumerator)new AudioDeviceEnumerator();
                AudioDeviceDiscovery.RefreshCaptureEndpoints(enumerator, inputs);
                AudioDeviceDiscovery.RefreshLoopback(enumerator, ref loopbackId, ref loopback);
                hasLoopback = loopback != null;
                Volatile.Write(ref activeInputs, inputs.Count);
                var preferred = AudioDeviceDiscovery.WindowsDefaultEndpoint(enumerator, 1);
                defaultEndpoint = preferred ?? "";
                initialized.TrySetResult(true);
                var clock = Stopwatch.StartNew();
                long nextScan = RescanMs;
                long nextFrame = FrameMs;
                string selected = null;
                string pinned = null;
                var preference = Path.Combine(VoiceDiagnostics.DirectoryPath, "voice-input.txt");
                try { if (File.Exists(preference)) pinned = File.ReadAllText(preference).Trim(); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                var route = new MicrophoneRouting();
                while (!stopped)
                {
                    if (clock.ElapsedMilliseconds >= nextScan)
                    {
                        try { AudioDeviceDiscovery.RefreshCaptureEndpoints(enumerator, inputs); }
                        catch (COMException) { }
                        AudioDeviceDiscovery.RefreshLoopback(enumerator, ref loopbackId, ref loopback);
                        hasLoopback = loopback != null;
                        preferred = AudioDeviceDiscovery.WindowsDefaultEndpoint(enumerator, 1);
                        defaultEndpoint = preferred ?? "";
                        nextScan = clock.ElapsedMilliseconds + RescanMs;
                    }
                    string best = null, fallbackMuted = null;
                    bool pinnedAvailable = false;
                    double strongest = -1, selectedActivity = -1, preferredActivity = -1;
                    double preferredEnergy = 0;
                    int muted = 0, totalDiscontinuities = 0, totalNoPackets = 0;
                    foreach (var input in inputs)
                    {
                        double activity;
                        bool isMuted;
                        try
                        {
                            activity = input.Value.ReadActivity();
                            isMuted = input.Value.IsMuted();
                        }
                        catch (COMException) { failed.Add(input.Key); continue; }
                        totalDiscontinuities += input.Value.Discontinuities;
                        totalNoPackets += input.Value.NoPacketFrames;
                        if (isMuted)
                        {
                            muted++;
                            if (fallbackMuted == null) fallbackMuted = input.Key;
                            continue;
                        }
                        if (activity > strongest) { best = input.Key; strongest = activity; }
                        if (string.Equals(input.Key, pinned, StringComparison.OrdinalIgnoreCase)) pinnedAvailable = true;
                        if (input.Key == selected) selectedActivity = activity;
                        if (string.Equals(input.Key, preferred, StringComparison.OrdinalIgnoreCase))
                        {
                            preferredActivity = activity;
                            preferredEnergy = InputEndpoint.SignalEnergy(input.Value.Frame);
                        }
                    }
                    foreach (var id in failed) { inputs[id].Dispose(); inputs.Remove(id); }
                    failed.Clear();
                    Volatile.Write(ref activeInputs, inputs.Count);
                    Volatile.Write(ref mutedInputs, muted);
                    Volatile.Write(ref discontinuities, totalDiscontinuities);
                    Volatile.Write(ref noPacketFrames, totalNoPackets);

                    var nextSelected = route.Select(selected, selectedActivity, best, strongest,
                        preferredActivity >= 0 ? preferred : null, preferredActivity) ?? fallbackMuted;
                    if (selectedActivity >= 0 && Stopwatch.GetTimestamp() < Interlocked.Read(ref holdRouteUntil))
                        nextSelected = selected;
                    else if (pinnedAvailable)
                        nextSelected = route.PreferDefaultSpeech(selected,
                            preferredActivity >= 0 ? preferred : null, preferredActivity, preferredEnergy, pinned);
                    if (nextSelected != selected && nextSelected != null)
                    {
                        if (selected != null) Interlocked.Increment(ref routeChanges);
                        VoiceTelemetry.Mark("mic_route", ShortEndpoint(nextSelected));
                    }
                    selected = nextSelected;
                    selectedEndpoint = selected ?? "";

                    bool loopbackReady = false;
                    if (loopback != null)
                    {
                        try { loopback.ReadFrame(); loopbackReady = true; }
                        catch (COMException)
                        {
                            loopback.Dispose();
                            loopback = null;
                            loopbackId = null;
                            hasLoopback = false;
                        }
                    }
                    bool selectedVoiced = selected != null && (selected == best ? strongest > 0 :
                        string.Equals(selected, preferred, StringComparison.OrdinalIgnoreCase) ? preferredActivity > 0 :
                        selectedActivity > 0);
                    Publish(selected == null ? null : inputs[selected].Frame,
                        loopbackReady ? loopback.Frame : null, loopbackReady, selectedVoiced, Stopwatch.GetTimestamp());
                    lock (gate)
                    {
                        int wait = (int)(nextFrame - clock.ElapsedMilliseconds);
                        if (!stopped && wait > 0) Monitor.Wait(gate, wait);
                    }
                    nextFrame = Math.Max(nextFrame + FrameMs, clock.ElapsedMilliseconds + 1);
                }
            }
            catch (Exception failure) { initialized.TrySetException(failure); }
            finally
            {
                if (loopback != null) loopback.Dispose();
                foreach (var input in inputs.Values) input.Dispose();
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
                lock (gate) { stopped = true; Monitor.PulseAll(gate); }
            }
        }

        protected override void Dispose(bool disposing)
        {
            lock (gate) { stopped = true; backlog.Clear(); Monitor.PulseAll(gate); }
            if (disposing && pump.IsAlive) pump.Join(1500);
            base.Dispose(disposing);
        }

        public override bool CanRead { get { return !stopped; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { return AdvertisedLength; } }
        public override long Position
        {
            get { return Interlocked.Read(ref position); }
            set { Seek(value, SeekOrigin.Begin); }
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin)
        {
            long current = Position;
            if ((origin == SeekOrigin.Current && offset == 0) ||
                (origin == SeekOrigin.Begin && offset == current)) return current;
            throw new NotSupportedException("Live microphone audio cannot be replayed.");
        }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }
}
