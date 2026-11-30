using System;
using System.IO;
using System.Speech.Synthesis;
using System.Threading;

namespace Oliver.Voice
{
    public static class DesktopAssistantChecks
    {
        public static void Run()
        {
            var download = SteamDownloads.ReadManifest(
                "\"AppState\" { \"name\" \"Example Game\" \"appid\" \"42\" \"StateFlags\" \"1048832\" " +
                "\"BytesToDownload\" \"8000\" \"BytesDownloaded\" \"2000\" }");
            if (download.Name != "Example Game" || !download.Describe().Contains("25 percent"))
                throw new InvalidOperationException("Steam download progress was not grounded in its current byte count.");
            if (SteamDownloads.ReadManifest("\"AppState\" { \"name\" \"Old Game\" \"StateFlags\" \"4\" " +
                "\"BytesToDownload\" \"8000\" \"BytesDownloaded\" \"8000\" }") != null)
                throw new InvalidOperationException("A finished Steam download was reported as active.");
            var patch = SteamDownloads.ReadManifest("\"AppState\" { \"name\" \"Example Game\" \"StateFlags\" \"2097408\" " +
                "\"BytesToDownload\" \"8000\" \"BytesDownloaded\" \"8000\" \"BytesToStage\" \"20000\" \"BytesStaged\" \"10000\" }");
            if (!patch.Describe().Contains("patching") || !patch.Describe().Contains("50 percent"))
                throw new InvalidOperationException("Steam patching was confused with downloading.");

            if (VoiceDownloadStatus.Requested("How far along is my Steam download?") != DownloadSources.Steam ||
                VoiceDownloadStatus.Requested("What's still downloading?") != DownloadSources.Both ||
                VoiceDownloadStatus.Requested("Download Steam for me") != DownloadSources.None)
                throw new InvalidOperationException("Progress questions and download actions were mixed up.");
            var brave = BraveDownloads.ParseProgress("example.zip", "150 KB/s - 0.5 MB of 2.0 MB, 10 seconds left");
            if (brave == null || brave.Current != 524288 || brave.Total != 2097152 ||
                !brave.Describe(remaining: true).Contains("1.5 megabytes left") ||
                BraveDownloads.ParseProgress("previous.zip", "2.0 MB") != null)
                throw new InvalidOperationException("Brave's live status was read as completed, or vice versa.");
            if (VoiceDraftFormatting.Format("Thanks comma new line see you soon period") != "Thanks,\nsee you soon.")
                throw new InvalidOperationException("Dictation lost the requested layout.");
            if (!VoiceMediaSession.SkipsOpening(VoiceMediaIntent.Parse(
                    "open Brave then open YouTube and play Sunflower", MusicService.None), 0))
                throw new InvalidOperationException("An extra Brave window would be launched before YouTube.");
            if (VoiceMediaDesktop.ChooseBrowser(false, "msedge", _ => true) != "msedge" ||
                VoiceMediaDesktop.ChooseBrowser(true, "msedge", _ => true) != "brave" ||
                VoiceMediaDesktop.ChooseBrowser(false, "Discord", name => name == "chrome") != "chrome")
                throw new InvalidOperationException("An existing or explicitly requested browser was ignored.");
            var navigation = new VoiceConversation(null);
            foreach (var words in new[] { "Oliver, open Netflix on my browser.",
                         "Can you pull up Netflix for me?", "Take me to Netflix in Brave." })
            {
                var open = navigation.Reply(words, CancellationToken.None);
                if (open.AfterSpeech == null || open.Speech != "Opening Netflix.")
                    throw new InvalidOperationException("A natural Netflix request did not reach website navigation.");
            }
            var site = new WebsiteNavigation();
            var known = site.Resolve("Open Netflix on my browser.");
            var correction = site.Resolve("Use Edge instead.");
            site.Reset();
            if (known == null || known.Address.AbsoluteUri != "https://www.netflix.com/" || known.Browser != null ||
                correction == null || correction.Address != known.Address || correction.Browser != "msedge" ||
                site.Resolve("use Edge") != null || site.Resolve("Don't open Netflix") != null ||
                site.Resolve("Open Netflix in Firefox") != null ||
                !WebsiteNavigation.MatchesObservedPage(known.Address, new Uri("https://www.netflix.com/in/")) ||
                WebsiteNavigation.MatchesObservedPage(known.Address, new Uri("https://netflix.com.example.org/")) ||
                WebsiteNavigation.IsTrustedStart(new Uri("https://user@www.netflix.com/")))
                throw new InvalidOperationException("The website action lost context or accepted an untrusted destination.");
            var redirected = navigation.Reply("Actually, use Edge.", CancellationToken.None);
            if (redirected.Speech != "Opening Netflix." || redirected.AfterSpeech == null)
                throw new InvalidOperationException("The conversation lost its destination on a browser correction.");
            CheckEcho();
            var close = new VoiceConversation(null).Reply("Could you close Brave for me?", CancellationToken.None);
            if (!close.Speech.Contains("Brave") ||
                DesktopWindowClose.Target("Could you close Brave for me?") != "Brave" ||
                DesktopWindowClose.Target("Close this window.") != "this window" ||
                DesktopWindowClose.Target("Can you close VS Code instead?") != "Visual Studio Code" ||
                DesktopWindowClose.Target("Explain how to close Brave.") != null ||
                new VoiceConversation(null).Reply("Close all apps", CancellationToken.None).AfterSpeech != null)
                throw new InvalidOperationException("A spoken close request did not route to a Windows action.");
            var first = new DesktopWindows.WindowToClose(new IntPtr(3), 10);
            var second = new DesktopWindows.WindowToClose(new IntPtr(7), 10);
            if (DesktopWindowClose.ChooseWindow(new[] { first, second }, second.Handle) != second ||
                DesktopWindowClose.ChooseWindow(new[] { first, second }, IntPtr.Zero) != null ||
                DesktopWindowClose.ChooseWindow(new[] { first }, IntPtr.Zero) != first)
                throw new InvalidOperationException("Closing could target the wrong window when an app has several.");

            var text = "Wait, open Discord instead.";
            using (var operation = new ManualResetEventSlim())
            using (var end = new ManualResetEventSlim())
            {
                var input = new SimulatedInterrupt(operation, end, text);
                string next;
                var completed = VoiceTurn.Run(input, "Already speaking.", stopping =>
                {
                    operation.Set();
                    if (!stopping.WaitHandle.WaitOne(1500))
                        throw new InvalidOperationException("The current reply was not interrupted.");
                    stopping.ThrowIfCancellationRequested();
                    return true;
                }, CancellationToken.None, out next);
                if (completed || next != text || !end.IsSet)
                    throw new InvalidOperationException("The interruption lost the new turn.");
            }
            CheckContinuousListening();
            using (var wave = new MemoryStream())
            {
                if (!VoiceReadout.Speak("Hey. I'm here.", CancellationToken.None, wave, softer: true) ||
                    wave.Length < 512)
                    throw new InvalidOperationException("The softer voice produced no audible PCM.");
            }
            using (var voice = new SpeechSynthesizer())
            {
                var configure = typeof(VoiceReadout).GetMethod("ConfigureDesktopVoice",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                configure.Invoke(null, new object[] { voice });
                if (voice.Voice.Gender != VoiceGender.Male || voice.Rate >= 0 || voice.Volume > 65)
                    throw new InvalidOperationException("The desktop voice must be male and keep the gentler delivery.");
            }
        }

        private static void CheckContinuousListening()
        {
            using (var ready = new ManualResetEventSlim())
            {
                var input = new FollowUp(ready);
                string next;
                var complete = VoiceTurn.Run(input, "Opening Brave.", stopping => true, CancellationToken.None,
                    out next, () => ready.Set(), followUpMilliseconds: 400);
                if (!complete || next != "Close Brave." || input.Captures != 1)
                    throw new InvalidOperationException("The follow-up was lost between speaking and listening.");
            }
        }

        private sealed class FollowUp : IConversationInterruption
        {
            private readonly ManualResetEventSlim ready;
            public int Captures;
            public FollowUp(ManualResetEventSlim ready) { this.ready = ready; }
            public string CaptureInterruption(string speaking, Action onSpeech, Action cutOff, CancellationToken stopping)
            {
                Captures++;
                if (!ready.Wait(1500, stopping)) return null;
                onSpeech();
                return stopping.WaitHandle.WaitOne(650) ? null : "Close Brave.";
            }
        }

        private static void CheckEcho()
        {
            using (var echo = new PlaybackEcho(attach: false))
            {
                var random = new Random(701);
                var played = new short[InputEndpoint.FrameSamples];
                var quiet = new short[InputEndpoint.FrameSamples];
                var heard = new byte[InputEndpoint.FrameSamples * 2];
                for (var i = 0; i < played.Length; i++)
                    played[i] = (short)(i % 8 == 0 ? random.Next(-9000, 9000) : played[i - 1]);
                echo.Matches(heard, played);
                var acoustic = Array.ConvertAll(played, sample => (short)(sample / 3));
                Buffer.BlockCopy(acoustic, 0, heard, 0, heard.Length);
                if (!echo.Matches(heard, quiet))
                    throw new InvalidOperationException("Delayed playback triggered an interruption.");
                for (var i = 0; i < acoustic.Length; i++) acoustic[i] = (short)random.Next(-12000, 12000);
                Buffer.BlockCopy(acoustic, 0, heard, 0, heard.Length);
                if (echo.Matches(heard, quiet))
                    throw new InvalidOperationException("Unrelated microphone audio was rejected as playback.");
            }
            if (!WindowsListener.LooksLikePlayback("opening calculator", "Opening Calculator.") ||
                WindowsListener.LooksLikePlayback("Open Discord instead", "Opening Calculator."))
                throw new InvalidOperationException("The fallback self-voice check misidentified an interruption.");
        }

        private sealed class SimulatedInterrupt : IConversationInterruption
        {
            private readonly ManualResetEventSlim operation;
            private readonly ManualResetEventSlim end;
            private readonly string text;

            public SimulatedInterrupt(ManualResetEventSlim operation, ManualResetEventSlim end, string text)
            {
                this.operation = operation;
                this.end = end;
                this.text = text;
            }

            public string CaptureInterruption(string speaking, Action onSpeech, Action cutOff, CancellationToken stopping)
            {
                if (!operation.Wait(1500, stopping)) throw new InvalidOperationException("The reply did not start.");
                cutOff();
                end.Set();
                return text;
            }
        }
    }
}

