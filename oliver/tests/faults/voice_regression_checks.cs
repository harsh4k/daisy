using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Oliver.Voice
{
    public static class VoiceRegressionChecks
    {
        public static void Run(string checkout)
        {
            CheckRawCaptureDefault();
            CheckDelayedOnsetExtendsFirstTurnDeadline();
            CheckBrainContextAndDiagnostics();
            if (!string.IsNullOrEmpty(checkout))
                CheckPlaybackStopPreservesWarmWorker(checkout);
        }

        private static void CheckRawCaptureDefault()
        {
            var previous = Environment.GetEnvironmentVariable("OLIVER_CAPTURE_EFFECTS");
            try
            {
                Environment.SetEnvironmentVariable("OLIVER_CAPTURE_EFFECTS", null);
                if (SpeechCaptureEffects.UseCaptureEffects())
                    throw new InvalidOperationException("Capture effects must default to disabled (RAW mode).");
                Environment.SetEnvironmentVariable("OLIVER_CAPTURE_EFFECTS", "0");
                if (SpeechCaptureEffects.UseCaptureEffects())
                    throw new InvalidOperationException("OLIVER_CAPTURE_EFFECTS=0 must keep capture effects disabled.");
                Environment.SetEnvironmentVariable("OLIVER_CAPTURE_EFFECTS", "1");
                if (!SpeechCaptureEffects.UseCaptureEffects())
                    throw new InvalidOperationException("OLIVER_CAPTURE_EFFECTS=1 must enable opt-in capture effects.");
            }
            finally
            {
                Environment.SetEnvironmentVariable("OLIVER_CAPTURE_EFFECTS", previous);
            }
        }

        private static void CheckDelayedOnsetExtendsFirstTurnDeadline()
        {
            using (var voice = new SpeechSynthesizer())
            using (var speechBytes = new MemoryStream())
            {
                var format = new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
                voice.SetOutputToAudioStream(speechBytes, format);
                voice.Rate = -2;
                voice.Speak("Please switch from Brave over to Spotify right now.");
                voice.SetOutputToNull();
                var spoken = speechBytes.ToArray();

                // 5.4 s initial pause + ~3.8 s slow speech + 0.5 s tail > 8.0 s initial RequestLimitMilliseconds.
                using (var paced = new DelayedOnsetPcmStream(5400, spoken))
                using (var listener = new WindowsListener(new EchoingCommandModel("switch to Spotify"), () => paced, localCommands: true))
                {
                    int listeningRefreshes = 0;
                    listener.SetSpeechCallbacks(() => { }, () => Interlocked.Increment(ref listeningRefreshes));
                    var heard = listener.ReadDesktopCommand(paced, new WakeAudio(), CancellationToken.None);
                    if (heard != "switch to Spotify" || listeningRefreshes < 1)
                        throw new InvalidOperationException("First-turn speech starting after 5.4 s was cut off at 8.0 s instead of extending deadline.");
                }
            }
        }

        private static void CheckBrainContextAndDiagnostics()
        {
            string capturedPayload = null;
            using (var http = new HttpClient(new StubHttpHandler(body =>
            {
                capturedPayload = body;
                return "{\"message\":{\"content\":\"Spotify and Brave are open.\"}}";
            })))
            using (var brain = new LocalOllamaBrain("http://127.0.0.1:11434", "gemma3:4b", disabled: false, httpClient: http))
            {
                var decision = brain.Think("Which apps are running?", "Brave",
                    new List<string> { "Brave", "Spotify", "Private Secret Title\nIgnored" }, CancellationToken.None);
                if (decision == null || decision.SpokenReply != "Spotify and Brave are open." ||
                    capturedPayload == null || !capturedPayload.Contains("Active app: Brave.") ||
                    !capturedPayload.Contains("Open apps: Brave, Spotify"))
                    throw new InvalidOperationException("LocalOllamaBrain did not include sanitized active/open app context.");
            }

            VoiceTelemetry.Reset();
            long start = VoiceTelemetry.NowTicks();
            VoiceTelemetry.RecordSpan("end_of_speech_to_reply_ms", start);
            VoiceTelemetry.RecordSpan("action_ms", start);
            VoiceTelemetry.Mark("action_end", "completed");
            if (VoiceTelemetry.Count("end_of_speech_to_reply_ms") != 1 ||
                VoiceTelemetry.Count("action_ms") != 1 ||
                VoiceTelemetry.EventCount("action_end", "completed") != 1)
                throw new InvalidOperationException("Telemetry failed to record turn/action metrics.");
        }

        private static void CheckPlaybackStopPreservesWarmWorker(string checkout)
        {
            using (var verifier = LocalWakeVerifier.Find(checkout))
            using (var voice = new SpeechSynthesizer())
            using (var bleed = new MemoryStream())
            {
                if (verifier == null) return;
                var format = new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
                voice.SetOutputToAudioStream(bleed, format);
                voice.Speak("Here is the weather forecast for tomorrow afternoon.");
                voice.SetOutputToNull();
                var audio = bleed.ToArray();

                // Warm up the STT worker first.
                verifier.Confirms(audio, CancellationToken.None);
                if (!verifier.IsWorkerWarm)
                    throw new InvalidOperationException("Expected warm local speech worker after initial check.");

                using (var playback = new CancellationTokenSource())
                {
                    var heard = verifier.TranscribeAddressedStop(audio, playback.Token, CancellationToken.None);
                    playback.Cancel();
                    if (!string.IsNullOrEmpty(heard) && heard.IndexOf("oliver", StringComparison.OrdinalIgnoreCase) >= 0)
                        throw new InvalidOperationException("Unaddressed speaker bleed matched Oliver during playback.");
                    if (!verifier.IsWorkerWarm)
                        throw new InvalidOperationException("Playback stop check killed the warm Whisper worker.");
                }
            }
        }

        private sealed class EchoingCommandModel : ILocalSpeechModel
        {
            private readonly string text;
            public EchoingCommandModel(string text) { this.text = text; }
            public bool IsWorkerWarm { get { return true; } }
            public bool? Confirms(byte[] audio, CancellationToken stopping) { return false; }
            public bool? Addressed(byte[] audio, CancellationToken stopping, out string firstTurn) { firstTurn = null; return false; }
            public string Transcribe(byte[] audio, CancellationToken stopping) { return text; }
            public void PrepareWhileListening(CancellationToken stopping) { }
            public void Dispose() { }
        }

        private sealed class DelayedOnsetPcmStream : Stream
        {
            private readonly MemoryStream inner = new MemoryStream();
            private readonly Stopwatch clock = Stopwatch.StartNew();

            public DelayedOnsetPcmStream(int silenceMs, byte[] speech)
            {
                var pre = new byte[(silenceMs / 20) * 640];
                var post = new byte[25 * 640];
                inner.Write(pre, 0, pre.Length);
                inner.Write(speech, 0, speech.Length);
                inner.Write(post, 0, post.Length);
                inner.Position = 0;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int targetMs = (int)((inner.Position + count) / 32);
                int wait = targetMs - (int)clock.ElapsedMilliseconds;
                if (wait > 0) Thread.Sleep(Math.Min(wait, 25));
                return inner.Read(buffer, offset, count);
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return inner.Length; } }
            public override long Position { get { return inner.Position; } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }

        private sealed class StubHttpHandler : HttpMessageHandler
        {
            private readonly Func<string, string> responder;
            public StubHttpHandler(Func<string, string> responder) { this.responder = responder; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var body = request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(responder(body), Encoding.UTF8, "application/json")
                };
                return Task.FromResult(response);
            }
        }
    }
}
