using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Oliver.Voice
{
    internal interface ILocalSpeechModel : IDisposable
    {
        bool IsWorkerWarm { get; }
        bool? Confirms(byte[] audio, CancellationToken stopping);
        bool? Addressed(byte[] audio, CancellationToken stopping, out string firstTurn);
        string Transcribe(byte[] audio, CancellationToken stopping);
        void PrepareWhileListening(CancellationToken stopping);
    }

    internal sealed partial class LocalWakeVerifier : ILocalSpeechModel
    {
        private const int IdleMilliseconds = 25000;
        private readonly string python;
        private readonly string script;
        private readonly string model;
        private readonly object gate = new object();
        private readonly Timer idleTimer;
        private readonly Stopwatch sinceRequest = new Stopwatch();
        private Process process;
        private int preparing;
        private bool disposed;
        private LocalWakeVerifier detector;
        private readonly bool detecting;
        internal bool HasKeywordSpotter { get; private set; }

        private LocalWakeVerifier(string python, string script, string model)
        {
            this.python = python;
            this.script = script;
            this.model = model;
            detecting = Path.GetFileName(script) == "detect_speech.py";
            idleTimer = new Timer(_ => ReleaseIdleWorker(), null, Timeout.Infinite, Timeout.Infinite);
        }

        public bool IsWorkerWarm
        {
            get
            {
                lock (gate) return !disposed && process != null && !process.HasExited;
            }
        }

        public static LocalWakeVerifier Find(string checkout)
        {
            if (checkout == null) return null;
            var python = Path.Combine(checkout, ".expo", "voice-env", "Scripts", "python.exe");
            var script = Path.Combine(checkout, "services", "speech", "verify_wake.py");
            var model = Path.Combine(checkout, ".expo", "voice-model-base");
            return File.Exists(python) && File.Exists(script) && File.Exists(Path.Combine(model, "model.bin"))
                ? new LocalWakeVerifier(python, script, model) {
                    HasKeywordSpotter = File.Exists(Path.Combine(Path.GetDirectoryName(python), "..", "Lib", "site-packages", "sherpa_onnx", "__init__.py"))
                        && File.Exists(Path.Combine(checkout, ".expo", "sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01", "tokens.txt")),
                    detector = new LocalWakeVerifier(python, Path.Combine(Path.GetDirectoryName(script), "detect_speech.py"), model)
                } : null;
        }

        private bool HasSpeech(byte[] audio, CancellationToken stopping)
        {
            var decision = detector.Exchange(Convert.ToBase64String(audio), stopping);
            VoiceTelemetry.Mark("vad", decision == "speech" ? "speech" : decision == "noise" ? "noise" : "error");
            return decision == "speech";
        }

        internal string SpeechFrames(byte[] context, CancellationToken stopping)
        {
            var result = detector.Exchange("frames " + Convert.ToBase64String(context), stopping);
            if (result != null && result.Length == 10 && result.StartsWith("bits ", StringComparison.Ordinal))
                return result.Substring(5);
            throw new IOException("Local speech activity detection is unavailable.");
        }

        public bool? Confirms(byte[] audio, CancellationToken stopping)
        {
            var reply = Exchange(Convert.ToBase64String(audio), stopping);
            if (reply == "wake") return true;
            if (reply == "other") return false;
            return Reset();
        }

        public bool? Addressed(byte[] audio, CancellationToken stopping, out string firstTurn)
        {
            return Addressed(audio, stopping, out firstTurn, null);
        }

        internal bool? Addressed(byte[] audio, CancellationToken stopping, out string firstTurn, Action onFullPhrase,
            bool recentlyListening = false)
        {
            firstTurn = null;
            var encoded = Convert.ToBase64String(audio);
            var screened = detector.Exchange((HasKeywordSpotter ? "keyword " : "") + encoded, stopping);
            if (screened == null && HasKeywordSpotter) screened = detector.Exchange(encoded, stopping);
            bool fullPhrase = screened == "wake_phrase";
            if (fullPhrase && onFullPhrase != null) onFullPhrase();
            var keyword = fullPhrase || screened == "keyword";
            VoiceTelemetry.Mark("vad", keyword ? "keyword" : screened == "speech" ? "speech" : screened == "noise" ? "noise" : "error");
            if (!keyword && screened != "speech") return false;
            var prefix = recentlyListening ? (keyword ? "keyword_rearm " : "rearm ") : (keyword ? "keyword_address " : "address ");
            var reply = Exchange(prefix + encoded, stopping);
            if (reply == "wake") return true;
            if ((reply == "other" || reply == null) && fullPhrase)
            {
                VoiceTelemetry.Mark("wake_detected", "acoustic_phrase");
                return true;
            }
            if (reply == "other") return false;
            if (reply != null && reply.Length <= 4104 && reply.StartsWith("address ", StringComparison.Ordinal))
            {
                try
                {
                    firstTurn = Encoding.UTF8.GetString(Convert.FromBase64String(reply.Substring(8))).Trim();
                    if (firstTurn.Length > 0) return true;
                }
                catch (FormatException) { return Reset(); }
            }
            return Reset();
        }

        public string Transcribe(byte[] audio, CancellationToken stopping)
        {
            if (!HasSpeech(audio, stopping)) return "";
            return DecodeCommand(Convert.ToBase64String(audio), stopping);
        }

        internal string TranscribeAddressedStop(byte[] audio, CancellationToken playbackStopping, CancellationToken sessionStopping)
        {
            var encoded = Convert.ToBase64String(audio);
            if (HasKeywordSpotter)
            {
                var screened = detector.Exchange("keyword " + encoded, playbackStopping);
                if (screened != null)
                {
                    var keyword = screened == "wake_phrase" || screened == "keyword";
                    VoiceTelemetry.Mark("vad", keyword ? "keyword" : screened == "speech" ? "speech" : screened == "noise" ? "noise" : "error");
                    if (!keyword) return "";
                }
                else if (!HasSpeech(audio, playbackStopping)) return "";
            }
            else if (!HasSpeech(audio, playbackStopping)) return "";

            if (playbackStopping.IsCancellationRequested) return "";
            return DecodeCommand(encoded, sessionStopping);
        }

        private string DecodeCommand(string encoded, CancellationToken stopping)
        {
            var reply = Exchange("command " + encoded, stopping);
            if (reply != null && reply.Length <= 16005 && reply.StartsWith("text ", StringComparison.Ordinal))
            {
                try { return Encoding.UTF8.GetString(Convert.FromBase64String(reply.Substring(5))).Trim(); }
                catch (FormatException) { return ResetTranscript(); }
            }
            return ResetTranscript();
        }

        public void PrepareWhileListening(CancellationToken stopping)
        {
            if (detector != null) detector.PrepareWhileListening(stopping);
            if (stopping.IsCancellationRequested || Interlocked.CompareExchange(ref preparing, 1, 0) != 0)
                return;
            if (!ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    lock (gate)
                    {
                        if (disposed || stopping.IsCancellationRequested) return;
                        try { if (EnsureProcess(stopping)) ScheduleIdleRelease(); }
                        catch (Exception) { CloseWorker(); }
                    }
                }
                finally { Volatile.Write(ref preparing, 0); }
            })) Volatile.Write(ref preparing, 0);
        }

        private string Exchange(string request, CancellationToken stopping)
        {
            lock (gate)
            {
                if (disposed) return null;
                bool warm = process != null && !process.HasExited;
                long started = VoiceTelemetry.NowTicks();
                try
                {
                    if (!EnsureProcess(stopping)) return null;
                    var payload = Encoding.UTF8.GetBytes(request + "\n");
                    var write = process.StandardInput.BaseStream.WriteAsync(payload, 0, payload.Length, stopping);
                    if (!write.Wait(2000, stopping)) { CloseWorker(); return null; }
                    process.StandardInput.BaseStream.Flush();
                    var reply = process.StandardOutput.ReadLineAsync();
                    if (!reply.Wait(7000, stopping)) { CloseWorker(); return null; }
                    if (!request.StartsWith("frames ", StringComparison.Ordinal))
                        VoiceTelemetry.RecordSpan(detecting ? "vad_ms" : warm ? "stt_warm_ms" : "stt_cold_ms", started);
                    return reply.Result;
                }
                catch (OperationCanceledException) { CloseWorker(); throw; }
                catch (IOException) { CloseWorker(); return null; }
                catch (InvalidOperationException) { CloseWorker(); return null; }
                catch (Win32Exception) { CloseWorker(); return null; }
                catch (AggregateException error)
                {
                    if (!(error.InnerException is IOException)) throw;
                    CloseWorker();
                    return null;
                }
                finally
                {
                    if (process != null) ScheduleIdleRelease();
                }
            }
        }
    }
}
