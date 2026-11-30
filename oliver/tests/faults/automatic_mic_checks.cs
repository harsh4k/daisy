using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading;

namespace Oliver.Voice
{
    public static partial class AutomaticMicChecks
    {
        public static void Selection()
        {
            RecoversFromSteadyInputNoise();
            var headset = new MicrophoneRouting();
            if (headset.PreferDefaultSpeech("array", "jack", 5, 100, "array") != "array" ||
                headset.PreferDefaultSpeech("array", "jack", 8, 128 * 128, "array") != "jack" ||
                headset.PreferDefaultSpeech("jack", "jack", 0, 0, "array") != "jack" ||
                headset.PreferDefaultSpeech("jack", null, -1, 0, "array") != "array")
                throw new InvalidOperationException("The default headset did not take over cleanly from the built-in array.");
            var quiet = new MicrophoneSignal();
            for (int index = 0; index < 6; index++) quiet.Activity(0);
            if (quiet.Activity(850) <= 0)
                throw new InvalidOperationException("Digital silence was mistaken for missing microphone input.");
            var jack = new MicrophoneSignal();
            var array = new MicrophoneSignal();
            for (int index = 0; index < 10; ++index)
            {
                jack.Activity(100);
                array.Activity(250000);
            }
            double jackVoice = jack.Activity(850);
            double arrayNoise = array.Activity(290000);
            double arrayVoice = array.Activity(2000000);
            var router = new MicrophoneRouting();
            if (jackVoice <= 0 || arrayNoise != 0 || arrayVoice <= 0 ||
                router.Select(null, -1, "jack", jackVoice, "jack", jackVoice) != "jack" ||
                router.Select("jack", 0, "array", arrayVoice, "jack", 0) != "jack" ||
                router.Select("jack", -1, "array", arrayVoice, null, -1) != "array")
                throw new InvalidOperationException("Microphone routing followed noise, cut a pause, or missed a replacement input.");
            string selected = "array";
            for (int index = 0; index < 20; ++index)
                selected = router.Select(selected, 0, "array", 0, "jack", 0);
            if (selected != "jack" || router.Select("removed", -1, null, -1, null, -1) != null)
                throw new InvalidOperationException("The receiver did not return to the available Windows default after silence.");
            if (InputEndpoint.SignalEnergy(Enumerable.Repeat((short)1200, 320).ToArray()) != 0 ||
                InputEndpoint.SignalEnergy(new short[] { 1160, 1240 }) != 1600)
                throw new InvalidOperationException("A mic offset was mistaken for voice signal.");
        }

        private static void RecoversFromSteadyInputNoise()
        {
            using (var input = new MemoryStream())
            {
                var ambient = PcmFrame(500);
                var speech = PcmFrame(2200);
                for (int index = 0; index < 600; index++) input.Write(ambient, 0, ambient.Length);
                for (int index = 0; index < 70; index++) input.Write(speech, 0, speech.Length);
                for (int index = 0; index < 80; index++) input.Write(ambient, 0, ambient.Length);
                input.Position = 0;
                if (new WakeAudio().ReadUtterance(input, CancellationToken.None, addressed: true) == null)
                    throw new InvalidOperationException("The listener never recovered from sustained microphone noise.");
            }
        }

        private static byte[] PcmFrame(int amplitude)
        {
            var result = new byte[InputEndpoint.FrameSamples * 2];
            for (int index = 0; index < InputEndpoint.FrameSamples; ++index)
            {
                var sample = (short)(Math.Sin(index * Math.PI / 16) * amplitude);
                result[index * 2] = (byte)sample;
                result[index * 2 + 1] = (byte)(sample >> 8);
            }
            return result;
        }

        public static void PcmRecognition()
        {
            using (var voice = new SpeechSynthesizer())
            using (var pcm = new MemoryStream())
            using (var listener = new WindowsListener())
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6)))
            {
                var format = new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
                voice.SetOutputToAudioStream(pcm, format);
                voice.Speak("Oliver wake up");
                voice.SetOutputToNull();
                pcm.Position = 0;
                listener.UsePcmInput(pcm);
                if (!listener.HeardWake(timeout.Token))
                    throw new InvalidOperationException("The wake phrase was not recognized from streaming PCM.");
                listener.CloseInput();
            }
        }

        public static void LocalWakeConfirmation(string checkout)
        {
            using (var voice = new SpeechSynthesizer())
            using (var model = LocalWakeVerifier.Find(checkout))
            {
                if (model == null) throw new InvalidOperationException("The local wake model is missing.");
                var format = new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
                var silence = new byte[640 * 45];
                var voices = voice.GetInstalledVoices().Where(item => item.Enabled &&
                    item.VoiceInfo.Culture.TwoLetterISOLanguageName == "en");
                foreach (var installed in voices)
                {
                    voice.SelectVoice(installed.VoiceInfo.Name);
                    foreach (var phrase in new[] { "Oliver", "Oliver wake up", "Oliver, wake up", "Olivia",
                        "all over", "all over wake up", "Open Notepad", "I said Oliver wake up to my laptop" })
                    {
                        using (var pcm = new MemoryStream())
                        {
                            using (var spoken = new MemoryStream())
                            {
                                voice.SetOutputToAudioStream(spoken, format);
                                if (phrase == "Oliver, wake up")
                                {
                                    var prompt = new PromptBuilder();
                                    prompt.AppendText("Oliver");
                                    prompt.AppendBreak(TimeSpan.FromMilliseconds(500));
                                    prompt.AppendText("wake up");
                                    voice.Speak(prompt);
                                }
                                else voice.Speak(phrase);
                                voice.SetOutputToNull();
                                pcm.Write(silence, 0, silence.Length);
                                spoken.WriteTo(pcm);
                                pcm.Write(silence, 0, silence.Length);
                            }
                            pcm.Position = 0;
                            var clip = new WakeAudio().ReadUtterance(pcm, CancellationToken.None);
                            if (clip == null || model.Confirms(clip, CancellationToken.None) !=
                                phrase.StartsWith("Oliver", StringComparison.Ordinal))
                                throw new InvalidOperationException("Unexpected confirmation for test phrase: " + phrase);
                        }
                    }
                }
            }
        }

        public static void QuietWakeConfirmation(string checkout)
        {
            using (var voice = new SpeechSynthesizer())
            using (var model = LocalWakeVerifier.Find(checkout))
            {
                if (model == null) throw new InvalidOperationException("The local wake model is missing.");
                var format = new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
                foreach (var phrase in new[] { "Oliver", "Open Notepad" })
                {
                    using (var spoken = new MemoryStream())
                    using (var pcm = new MemoryStream())
                    {
                        voice.SetOutputToAudioStream(spoken, format);
                        voice.Speak(phrase);
                        voice.SetOutputToNull();
                        var quiet = QuietSpeech(spoken.ToArray(), 48);
                        var silence = new byte[640 * 45];
                        pcm.Write(silence, 0, silence.Length);
                        pcm.Write(quiet, 0, quiet.Length);
                        pcm.Write(silence, 0, silence.Length);
                        pcm.Position = 0;
                        var clip = new WakeAudio().ReadUtterance(pcm, CancellationToken.None);
                        if (phrase == "Oliver" && (clip == null || model.Confirms(clip, CancellationToken.None) != true))
                            throw new InvalidOperationException("Oliver was missed at quiet speech level.");
                        if (phrase != "Oliver" && clip != null && model.Confirms(clip, CancellationToken.None) == true)
                            throw new InvalidOperationException("Quiet unrelated speech woke Oliver.");
                    }
                }
            }
        }

        internal static byte[] QuietSpeech(byte[] speech, double targetRms = 125)
        {
            double peakRms = 1;
            for (int start = 0; start < speech.Length; start += 640)
            {
                double sum = 0;
                for (int j = start; j < Math.Min(start + 640, speech.Length); j += 2)
                    sum += Math.Pow(BitConverter.ToInt16(speech, j), 2);
                peakRms = Math.Max(peakRms, Math.Sqrt(sum / 320));
            }
            for (int index = 0; index < speech.Length; index += 2)
            {
                double scaled = BitConverter.ToInt16(speech, index) * (targetRms / peakRms);
                short sample = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, scaled));
                speech[index] = (byte)(sample & 255);
                speech[index + 1] = (byte)(sample >> 8);
            }
            return speech;
        }

        public static void DesktopCommandRouting()
        {
            var manualInputs = RunDesktopChannel(wake: false, manualListen: true);
            if (manualInputs.Length < 1 || manualInputs[0])
                throw new InvalidOperationException("Manual Listen did not use the selected Windows input.");

            var wakeInputs = RunDesktopChannel(wake: true, manualListen: false);
            if (wakeInputs.Length < 2 || !wakeInputs[0] || !wakeInputs[1])
                throw new InvalidOperationException("Hands-free input routing was: " +
                    string.Join(",", wakeInputs.Select(input => input.ToString())) + ".");
        }

        private static bool[] RunDesktopChannel(bool wake, bool manualListen)
        {
            var controls = new ControlReader();
            if (manualListen) controls.Send("{\"v\":1,\"type\":\"listen\"}\n");
            using (var speech = new RecordingSpeech(controls, wake))
            {
                new DesktopChannel(controls, new StringWriter()).Run(speech, wake,
                    (draft, answer, session, stopping) => "", null);
                return speech.Inputs.ToArray();
            }
        }

        private sealed class ControlReader : TextReader
        {
            private readonly BlockingCollection<char> characters = new BlockingCollection<char>();

            public override int Read()
            {
                try { return characters.Take(); }
                catch (InvalidOperationException) { return -1; }
            }

            public void Send(string value)
            {
                foreach (var character in value) characters.Add(character);
            }

            public void Finish() { characters.CompleteAdding(); }
        }

        private sealed class RecordingSpeech : IDesktopSpeech
        {
            private readonly ControlReader controls;
            private readonly bool wake;
            private bool wakeUsed;

            public readonly List<bool> Inputs = new List<bool>();

            public RecordingSpeech(ControlReader controls, bool wake)
            {
                this.controls = controls;
                this.wake = wake;
            }

            public void OpenMicrophone(bool automatic = true) { Inputs.Add(automatic); }
            public void CloseInput() { }
            public bool HeardWake(CancellationToken stopping)
            {
                stopping.ThrowIfCancellationRequested();
                if (!wake || wakeUsed) return false;
                wakeUsed = true;
                return true;
            }
            public string ReadRequest(CancellationToken stopping)
            {
                controls.Finish();
                return null;
            }
            public void Dispose() { }
        }
    }
}
