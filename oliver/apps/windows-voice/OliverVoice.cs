using System;
using System.IO;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Threading;

namespace Oliver.Voice
{
    public sealed partial class WindowsListener : IDisposable, IDesktopSpeech
    {
        private const string WakeWord = "Oliver";
        private const string WakePhrase = "Oliver wake up";
        private const float WakeConfidence = 0.85f;
        private const int MaximumWakeWordBytes = 73600;
        private const int RequestLimitMilliseconds = 8000;
        private static readonly TimeSpan WakeStartTolerance = TimeSpan.FromMilliseconds(400);
        private readonly SpeechRecognitionEngine recognizer;
        private readonly Grammar wake;
        private readonly DictationGrammar request;
        private readonly ILocalSpeechModel wakeVerifier;
        private readonly Func<Stream> createMicrophone;
        private readonly bool localCommands;
        private readonly bool inlineWake;
        private Stream microphone;
        private bool microphoneAttached;
        private WakeAudio wakeAudio;

        public WindowsListener() : this(null) { }

        internal WindowsListener(string checkout, bool localCommands = false, bool inlineWake = false)
            : this(LocalWakeVerifier.Find(checkout), () => new AutomaticMicrophone(), localCommands, inlineWake) { }

        internal WindowsListener(ILocalSpeechModel speechModel, Func<Stream> microphoneFactory,
            bool localCommands = false, bool inlineWake = false)
        {
            this.localCommands = localCommands;
            this.inlineWake = inlineWake;
            createMicrophone = microphoneFactory ?? (() => new AutomaticMicrophone());
            var installed = SpeechRecognitionEngine.InstalledRecognizers();
            var english = installed.FirstOrDefault(info => info.Culture.Name == "en-US")
                ?? installed.FirstOrDefault(info => info.Culture.TwoLetterISOLanguageName == "en");
            if (english == null)
            {
                if (speechModel != null) speechModel.Dispose();
                throw new InvalidOperationException("Install an English Speech language pack in Windows Settings and try again.");
            }

            recognizer = new SpeechRecognitionEngine(english);
            try
            {
                var phrases = new GrammarBuilder { Culture = english.Culture };
                phrases.Append(new Choices(WakeWord, WakePhrase, "Olivia", "Olivia wake up"));
                wake = new Grammar(phrases);
                request = new DictationGrammar { Enabled = false };
                recognizer.LoadGrammar(wake);
                recognizer.LoadGrammar(request);
                recognizer.InitialSilenceTimeout = TimeSpan.FromSeconds(5);
                recognizer.BabbleTimeout = TimeSpan.FromSeconds(4);
                recognizer.EndSilenceTimeout = TimeSpan.FromMilliseconds(600);
                recognizer.EndSilenceTimeoutAmbiguous = TimeSpan.FromMilliseconds(850);
                wakeVerifier = speechModel;
            }
            catch
            {
                recognizer.Dispose();
                if (speechModel != null) speechModel.Dispose();
                throw;
            }
        }

        public static void Run(VoiceTasks tasks, bool quiet, string checkout)
        {
            using (var microphone = VoiceMicrophone.Acquire())
            using (var stopping = new CancellationTokenSource())
            using (var listener = new WindowsListener(checkout))
            {
                ConsoleCancelEventHandler stop = (sender, args) => { args.Cancel = true; stopping.Cancel(); };
                Console.CancelKeyPress += stop;
                try
                {
                    if (tasks != null) tasks.Connect(stopping.Token);
                    while (!stopping.IsCancellationRequested)
                    {
                        listener.OpenMicrophone();
                        Console.WriteLine("Wake word on. Say “{0}”. Press Ctrl+C to stop.", WakeWord);
                        while (!listener.HeardWake(stopping.Token)) stopping.Token.ThrowIfCancellationRequested();
                        listener.CloseInput();
                        Console.WriteLine("Listening for one request…");
                        PlayCue();
                        stopping.Token.ThrowIfCancellationRequested();
                        listener.OpenMicrophone();
                        var text = listener.ReadRequest(stopping.Token);
                        listener.CloseInput();
                        Console.WriteLine(text == null ? "No request heard." : "Heard: " + text);
                        if (text != null && tasks != null)
                        {
                            var result = tasks.Handle(text, stopping.Token);
                            if (!quiet && result != null && !VoiceReadout.Speak(result, stopping.Token))
                                Console.WriteLine("Could not play the readout. The result is shown above.");
                        }
                    }
                }
                catch (OperationCanceledException) { if (!stopping.IsCancellationRequested) throw; }
                finally
                {
                    Console.CancelKeyPress -= stop;
                    Console.WriteLine("Wake word off.");
                }
            }
        }

        public void OpenMicrophone(bool automatic = true)
        {
            try
            {
                if (!automatic && (!localCommands || wakeVerifier == null))
                {
                    ReleaseMicrophone();
                    recognizer.SetInputToDefaultAudioDevice();
                    return;
                }
                if (microphone == null || !microphone.CanRead)
                {
                    ReleaseMicrophone();
                    microphone = createMicrophone();
                    wakeAudio = new WakeAudio(microphone is AutomaticMicrophone && inlineWake ? wakeVerifier as LocalWakeVerifier : null);
                    var auto = microphone as AutomaticMicrophone;
                    if (auto != null && auto.ActiveInputs == 0)
                    {
                        string selected = AutomaticMicrophone.ShortEndpoint(auto.SelectedEndpoint);
                        throw new InvalidOperationException("No active Windows capture endpoint is available (selected: " + selected + ").");
                    }
                }
            }
            catch (Exception error)
            {
                var endpoint = ActiveEndpoint;
                ReleaseMicrophone();
                var suffix = string.IsNullOrEmpty(endpoint) ? "" : " Selected endpoint: " + AutomaticMicrophone.ShortEndpoint(endpoint) + ".";
                throw new InvalidOperationException(
                    "Could not open Windows microphone input." + suffix + " Check Sound settings and desktop app microphone access.",
                    error);
            }
        }

        internal static void PlayCue()
        {
            // Keep wake transitions silent; Daisy's pill and console text show the listening state without a sharp beep.
        }

        public void UseWaveFile(string path) { recognizer.SetInputToWaveFile(path); }

        internal void UsePcmInput(Stream input)
        {
            recognizer.SetInputToAudioStream(input, new SpeechAudioFormatInfo(
                16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        }

        public void CloseInput()
        {
            try { recognizer.SetInputToNull(); }
            finally
            {
                microphoneAttached = false;
                if (!inlineWake || wakeVerifier == null) ReleaseMicrophone();
            }
        }

        private void ReleaseMicrophone()
        {
            if (microphone == null) return;
            microphone.Dispose();
            microphone = null;
            microphoneAttached = false;
        }

        public bool HeardWake(CancellationToken stopping)
        {
            if (wakeVerifier != null && microphone != null)
                return ReadWake(microphone, wakeAudio, stopping);
            return HeardWindowsWake(stopping);
        }

        public string ReadRequest(CancellationToken stopping)
        {
            if (localCommands && microphone != null && wakeVerifier != null)
                return ReadDesktopCommand(microphone, wakeAudio, stopping);
            return RecognizeRequest(stopping);
        }

        public void Dispose()
        {
            try { recognizer.Dispose(); }
            finally
            {
                try { ReleaseMicrophone(); }
                finally { if (wakeVerifier != null) wakeVerifier.Dispose(); }
            }
        }
    }
}
