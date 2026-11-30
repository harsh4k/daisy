using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading;

namespace Oliver.Voice
{
    public static class DesktopSpeechChecks
    {
        public static void Run(string checkout)
        {
            CheckIndependentWake();
            using (var speech = new SpeechSynthesizer { Volume = 15 })
            using (var listener = new WindowsListener(checkout, localCommands: true))
            {
                Check(listener, speech, "Open Notepad", "Open Notepad");
                Check(listener, speech, "Open Notepad", "Open Notepad", resting: true);
                Check(listener, speech, "Could you open Calculator please", "Open Calculator");
                Check(listener, speech, "Do you like Notepad", null);
                using (var silence = new MemoryStream(new byte[640 * 120]))
                    if (listener.ReadDesktopCommand(silence, new WakeAudio(), CancellationToken.None) != null)
                        throw new InvalidOperationException("Silence produced a command.");
            }
            using (var verifier = LocalWakeVerifier.Find(checkout))
            using (var speech = new SpeechSynthesizer())
            using (var audio = new MemoryStream())
            {
                if (verifier == null) throw new InvalidOperationException("No local model for the inline speech test.");
                var format = new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
                speech.SetOutputToAudioStream(audio, format);
                speech.Speak("Oliver, play Sunflower on YouTube on browser.");
                speech.SetOutputToNull();
                string first;
                var addressed = verifier.Addressed(audio.ToArray(), CancellationToken.None, out first);
                var plan = VoiceMediaIntent.Parse(first, MusicService.None);
                if (addressed != true || plan == null || plan.Count != 1 || plan[0].Service != MusicService.YouTube ||
                    !string.Equals(plan[0].Query, "Sunflower", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The one-turn Sunflower audio did not route correctly: " + first);
                CheckAddressedRequest(verifier, speech, format, 320);
                CheckAddressedRequest(verifier, speech, format, 0);
                CheckAddressedRequest(verifier, speech, format, 500);
                CheckWebsiteRequest(verifier, speech, format);
                CheckAddressOnly(verifier, speech, format, "Oliver", true);
                CheckAddressOnly(verifier, speech, format, "Oliver wake up", true);
                CheckAddressOnly(verifier, speech, format, "Olivia wake up", false);
                CheckAddressOnly(verifier, speech, format, "All over wake up", false);
                CheckAddressOnly(verifier, speech, format, "I told Oliver to open Calculator.", false);
                CheckSpeechLevels(verifier, speech, format);
            }
            CheckRepeatedAudio(checkout);
        }

        private static void CheckIndependentWake()
        {
            using (var voice = new SpeechSynthesizer())
            using (var listener = new WindowsListener(new RejectWake(), null, inlineWake: true))
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            foreach (var phrase in new[] { "Oliver wake up", "Olivia wake up", "Open Notepad" })
            {
                using (var input = new MemoryStream())
                {
                    var format = new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
                    WriteSpeech(input, voice, format, phrase, 1500);
                    input.Write(new byte[640 * 65], 0, 640 * 65);
                    input.Position = 0;
                    bool heard = listener.ReadWake(input, new WakeAudio(), deadline.Token);
                    if (heard != (phrase == "Oliver wake up") || listener.TakeWakeTurn() != null)
                        throw new InvalidOperationException("Windows wake fallback mishandled this fixture: " + phrase);
                }
            }
        }

        private sealed class RejectWake : ILocalSpeechModel
        {
            public bool IsWorkerWarm { get { return true; } }
            public bool? Confirms(byte[] audio, CancellationToken stopping) { return false; }
            public bool? Addressed(byte[] audio, CancellationToken stopping, out string firstTurn)
            { firstTurn = null; return false; }
            public string Transcribe(byte[] audio, CancellationToken stopping) { return ""; }
            public void PrepareWhileListening(CancellationToken stopping) { }
            public void Dispose() { }
        }

        public static void CheckRepeatedAudio(string checkout)
        {
            using (var listener = new WindowsListener(checkout, localCommands: true, inlineWake: true))
            using (var voice = new SpeechSynthesizer())
            using (var input = new MemoryStream())
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
            {
                var format = new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
                var silence = new byte[640 * 70];
                input.Write(silence, 0, silence.Length);
                WriteSpeech(input, voice, format, "Oliver", 52);
                input.Write(silence, 0, silence.Length);
                WriteSpeech(input, voice, format, "Open Notepad", 1000);
                input.Write(silence, 0, silence.Length);
                WriteSpeech(input, voice, format, "Oliver, could you open Calculator?", 3000);
                input.Write(silence, 0, silence.Length);
                input.Position = 0;
                var segmenter = new WakeAudio();
                var first = listener.ReadWake(input, segmenter, deadline.Token);
                var firstRequest = listener.TakeWakeTurn();
                var unrelated = listener.ReadWake(input, segmenter, deadline.Token);
                var second = listener.ReadWake(input, segmenter, deadline.Token);
                var secondRequest = listener.TakeWakeTurn();
                if (!first || firstRequest != null || unrelated || !second || !IsCalculator(secondRequest))
                    throw new InvalidOperationException(string.Format("Repeat fixture was {0}/{1}/{2}, requests {3}/{4}.",
                        first, unrelated, second, firstRequest, secondRequest));
                Console.WriteLine("PASS one receiver handled quiet Oliver, rejected unrelated speech, and accepted a louder second wake.");
            }
        }

        private static void CheckSpeechLevels(LocalWakeVerifier verifier, SpeechSynthesizer voice, SpeechAudioFormatInfo format)
        {
            int count = 0;
            var installed = voice.GetInstalledVoices().Where(item => item.Enabled &&
                item.VoiceInfo.Culture.TwoLetterISOLanguageName == "en").Take(3);
            foreach (var item in installed)
            {
                voice.SelectVoice(item.VoiceInfo.Name);
                foreach (var level in new[] { 42, 6200 })
                {
                    voice.Rate = level < 100 ? -2 : 2;
                    using (var stream = new MemoryStream())
                    {
                        var silence = new byte[640 * 45];
                        stream.Write(silence, 0, silence.Length);
                        WriteSpeech(stream, voice, format, "Oliver, could you open Calculator?", level);
                        stream.Write(silence, 0, silence.Length);
                        stream.Position = 0;
                        var clip = new WakeAudio().ReadUtterance(stream, CancellationToken.None, addressed: true);
                        string first = null;
                        bool? addressed = clip == null ? (bool?)null : verifier.Addressed(clip, CancellationToken.None, out first);
                        if (addressed != true || !IsCalculator(first))
                            throw new InvalidOperationException("The addressed Calculator request failed at RMS " + level +
                                " for " + item.VoiceInfo.Name + " (clip " + (clip == null ? 0 : clip.Length / 32) +
                                " ms, wake " + addressed + ", fixture text " + (first ?? "none") + ").");
                        ++count;
                    }
                }
            }
            if (count == 0) throw new InvalidOperationException("No English voices for the volume check.");
            Console.WriteLine("PASS " + count + " quiet and loud samples at varied speaking rates.");
        }

        private static bool IsCalculator(string text)
        {
            var draft = DesktopDraft.Parse(text, localApps: true);
            return draft != null && draft.Text == "Open Calculator";
        }

        private static void CheckWebsiteRequest(LocalWakeVerifier verifier, SpeechSynthesizer voice, SpeechAudioFormatInfo format)
        {
            using (var input = new MemoryStream())
            {
                var silence = new byte[640 * 45];
                input.Write(silence, 0, silence.Length);
                WriteSpeech(input, voice, format, "Oliver, open Netflix on my browser.", 0);
                input.Write(silence, 0, silence.Length);
                input.Position = 0;
                string first;
                var clip = new WakeAudio().ReadUtterance(input, CancellationToken.None, addressed: true);
                if (clip == null || verifier.Addressed(clip, CancellationToken.None, out first) != true ||
                    first == null || !IsNetflix(first))
                    throw new InvalidOperationException("The spoken Netflix request did not resolve as one voice turn.");
                Console.WriteLine("PASS one-turn spoken Netflix request reached website navigation.");
            }
        }

        private static bool IsNetflix(string text)
        {
            var request = new WebsiteNavigation().Resolve(text);
            return request != null && request.Name == "Netflix";
        }

        private static void CheckAddressOnly(LocalWakeVerifier verifier, SpeechSynthesizer voice,
            SpeechAudioFormatInfo format, string phrase, bool expectWake)
        {
            using (var input = new MemoryStream())
            {
                var silence = new byte[640 * 45];
                input.Write(silence, 0, silence.Length);
                WriteSpeech(input, voice, format, phrase, 0);
                input.Write(silence, 0, silence.Length);
                input.Position = 0;
                var clip = new WakeAudio().ReadUtterance(input, CancellationToken.None, addressed: true);
                string first;
                if (clip == null || verifier.Addressed(clip, CancellationToken.None, out first) != expectWake || first != null)
                    throw new InvalidOperationException("The combined listener misclassified: " + phrase);
            }
        }

        private static void CheckAddressedRequest(LocalWakeVerifier verifier, SpeechSynthesizer voice,
            SpeechAudioFormatInfo format, int pauseMs)
        {
            using (var input = new MemoryStream())
            {
                var silence = new byte[640 * 45];
                input.Write(silence, 0, silence.Length);
                WriteSpeech(input, voice, format, "Oliver", 0);
                input.Write(silence, 0, 32 * pauseMs);
                WriteSpeech(input, voice, format, "Can you open Calculator for me?", 95);
                var endOfSpeech = input.Position;
                input.Write(silence, 0, silence.Length);
                input.Position = 0;
                var clock = Stopwatch.StartNew();
                var clip = new WakeAudio().ReadUtterance(input, CancellationToken.None, addressed: true,
                    onSpeech: () => verifier.PrepareWhileListening(CancellationToken.None));
                string first = null;
                if (clip == null || verifier.Addressed(clip, CancellationToken.None, out first) != true ||
                    string.IsNullOrWhiteSpace(first) || first.IndexOf("Calculator", StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidOperationException("The addressed clip lost the softer request: " + (first ?? "(none)") +
                        ". Capture ended " + (input.Position - endOfSpeech) / 32 + " ms from the fixture end, with " +
                        (clip == null ? 0 : clip.Length / 32) + " ms of audio.");
                var draft = DesktopDraft.Parse(first, localApps: true);
                if (draft == null || draft.Text != "Open Calculator")
                    throw new InvalidOperationException("The polite in-line request did not resolve Calculator: " + first);
                var tail = (input.Position - endOfSpeech) / 32;
                if (tail > 500)
                    throw new InvalidOperationException("The addressed request took too long to end: " + tail + " ms.");
                Console.WriteLine("PASS one-turn Calculator with a " + pauseMs + " ms pause, " +
                    tail + " ms capture tail and " + clock.ElapsedMilliseconds + " ms fixture processing.");
            }
        }

        private static void WriteSpeech(Stream input, SpeechSynthesizer voice, SpeechAudioFormatInfo format,
            string text, int softLevel)
        {
            using (var segment = new MemoryStream())
            {
                voice.SetOutputToAudioStream(segment, format);
                try { voice.Speak(text); }
                finally { voice.SetOutputToNull(); }
                var bytes = segment.ToArray();
                if (softLevel > 0) bytes = AutomaticMicChecks.QuietSpeech(bytes, softLevel);
                // The synthesizer adds padding around each separate clip. The fixture supplies its own pause.
                int start = 0, end = bytes.Length;
                while (start < end && Math.Abs((int)BitConverter.ToInt16(bytes, start)) <= 4) start += 2;
                while (end > start && Math.Abs((int)BitConverter.ToInt16(bytes, end - 2)) <= 4) end -= 2;
                input.Write(bytes, start, end - start);
            }
        }

        private static void Check(WindowsListener listener, SpeechSynthesizer speech, string phrase, string expected,
            bool resting = false)
        {
            var format = new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
            using (var utterance = new MemoryStream())
            using (var stream = new MemoryStream())
            {
                speech.SetOutputToAudioStream(utterance, format);
                speech.Speak(phrase);
                speech.SetOutputToNull();
                var silence = new byte[640 * 45];
                stream.Write(silence, 0, silence.Length);
                if (resting)
                {
                    var quiet = AutomaticMicChecks.QuietSpeech(utterance.ToArray(), 48);
                    stream.Write(quiet, 0, quiet.Length);
                }
                else utterance.WriteTo(stream);
                stream.Write(silence, 0, silence.Length);
                stream.Position = 0;
                var transcript = listener.ReadDesktopCommand(stream, new WakeAudio(), CancellationToken.None);
                var draft = DesktopDraft.Parse(transcript, localApps: true);
                if (expected == null ? draft != null :
                    draft == null || draft.Action != "open_app" || draft.Text != expected)
                    throw new InvalidOperationException("Audio fixture “" + phrase + "” produced “" + transcript + "”.");
            }
        }
    }
}
