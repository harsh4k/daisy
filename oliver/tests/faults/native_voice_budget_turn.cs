using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;

namespace Oliver.Voice
{
    public static class NativeVoiceBudgetTurn
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [DllImport("user32", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string name, string title);
        [DllImport("user32")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32")]
        private static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32")]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l,
            uint flags, uint timeout, out IntPtr result);

        public static void Run(string root, int panelId, int browserId, string brave, string profile, int port, int turns)
        {
            if (SetThreadDpiAwarenessContext((IntPtr)(-4)) == IntPtr.Zero)
                throw new InvalidOperationException("Cannot measure the preview in physical pixels.");
            var panel = WaitForWindow(panelId, "DaisyNativeIsland");
            var browser = WaitForWindow(browserId, null);
            var speech = MakeSpeech();
            using (var verifier = LocalWakeVerifier.Find(root))
            {
                if (verifier == null) throw new InvalidOperationException("The configured local speech model is missing.");
                var conversation = new VoiceConversation(null);
                for (int index = 0; index < turns; index++)
                {
                    conversation.Reset();
                    using (var stopping = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                        Console.WriteLine(new JavaScriptSerializer().Serialize(RunTurn(panel, browser, browserId,
                            brave, profile, port, verifier, conversation, speech, stopping.Token, index == 0)));
                }
            }
        }

        private static object RunTurn(IntPtr panel, IntPtr browser, int browserId, string brave, string profile, int port,
            LocalWakeVerifier verifier, VoiceConversation conversation, byte[] speech, CancellationToken stopping, bool cold)
        {
            var clock = Stopwatch.StartNew();
            long lastSample = 900 + (speech.Length + 31) / 32;
            byte[] clip;
            using (var input = new TimedPcm(speech, clock, stopping))
            {
                clip = new WakeAudio().ReadUtterance(input, stopping, addressed: true,
                    onSpeech: () => verifier.PrepareWhileListening(stopping));
            }
            var captureEnded = clock.ElapsedMilliseconds;
            string request;
            if (clip == null || verifier.Addressed(clip, stopping, out request) != true || request == null)
                throw new InvalidOperationException("The spoken request failed wake and inline transcription.");
            var woke = clock.ElapsedMilliseconds;
            var compact = Bounds(panel);
            Send(panel, 0x02A1);
            Send(panel, 0x8001);
            var expanded = Bounds(panel);
            if (expanded.Bottom - expanded.Top <= compact.Bottom - compact.Top || expanded.Top != compact.Top ||
                Math.Abs(expanded.Left + expanded.Right - compact.Left - compact.Right) > 1)
                throw new InvalidOperationException("The native panel failed the centered hover check during voice.");
            var panelUpdated = clock.ElapsedMilliseconds;
            var route = new WebsiteNavigation().Resolve(request);
            var reply = conversation.Reply(request, stopping);
            if (route == null || route.Name != "Netflix" || reply.Speech != "Opening Netflix." || reply.AfterSpeech == null)
                throw new InvalidOperationException("Unexpected website route after wake.");
            var feedback = clock.ElapsedMilliseconds;
            using (var wave = new MemoryStream())
            {
                if (!VoiceReadout.Speak(reply.Speech, stopping, wave, softer: true) || wave.Length <= 44)
                    throw new InvalidOperationException("Oliver failed to synthesize his acknowledgment.");
            }
            var speechReady = clock.ElapsedMilliseconds;
            OpenAndVerify(brave, profile, browser, browserId, route.Address, stopping);
            var verified = clock.ElapsedMilliseconds;
            CloseTestTab(port, route.Address);
            Send(panel, 0x02A3);
            var collapsed = Bounds(panel);
            if (collapsed.Left != compact.Left || collapsed.Right != compact.Right || collapsed.Top != compact.Top ||
                collapsed.Bottom != compact.Bottom)
                throw new InvalidOperationException(string.Format("The native pill drifted from {0},{1},{2},{3} to {4},{5},{6},{7}.",
                    compact.Left, compact.Top, compact.Right, compact.Bottom,
                    collapsed.Left, collapsed.Top, collapsed.Right, collapsed.Bottom));
            return new { ColdWorker = cold, CaptureTailMs = captureEnded - lastSample,
                DecodeMs = woke - captureEnded, WakeToRenderedHoverMs = panelUpdated - woke,
                EndOfSpeechToFeedbackMs = feedback - lastSample, VoiceSynthesisMs = speechReady - feedback,
                BrowserVerificationMs = verified - speechReady, EndOfSpeechToVerifiedMs = verified - lastSample };
        }

        private static void OpenAndVerify(string brave, string profile, IntPtr browser, int browserId, Uri address,
            CancellationToken stopping)
        {
            if (!WebsiteNavigation.IsTrustedStart(address)) throw new InvalidOperationException("Untrusted test address.");
            VerifyDocument(browser, new Uri("https://www.netflix.com/"), mustBeAbsent: true, stopping: stopping);
            using (Process.Start(new ProcessStartInfo(brave) { UseShellExecute = false,
                Arguments = "--user-data-dir=\"" + profile + "\" --new-tab \"" + address.AbsoluteUri + "\"" })) { }
            if (!MediaAccessibility.BrowserShowsWebsite(address, "brave", stopping))
                throw new InvalidOperationException("Oliver could not verify Netflix through Windows accessibility.");
            VerifyDocument(browser, address, mustBeAbsent: false, stopping: stopping);
            uint owner;
            if (GetWindowThreadProcessId(browser, out owner) == 0 || owner != browserId)
                throw new InvalidOperationException("Netflix was not verified in the original isolated Brave window.");
        }

        private static void VerifyDocument(IntPtr browser, Uri address, bool mustBeAbsent, CancellationToken stopping)
        {
            var clock = Stopwatch.StartNew();
            var condition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);
            do
            {
                var window = AutomationElement.FromHandle(browser);
                foreach (AutomationElement document in window.FindAll(TreeScope.Descendants, condition))
                {
                    var value = document.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) as string;
                    Uri observed;
                    if (!Uri.TryCreate(value, UriKind.Absolute, out observed) ||
                        !WebsiteNavigation.MatchesObservedPage(address, observed)) continue;
                    if (mustBeAbsent) throw new InvalidOperationException("A Netflix page was already selected in the fixture.");
                    return;
                }
                if (mustBeAbsent) return;
                if (stopping.WaitHandle.WaitOne(80)) stopping.ThrowIfCancellationRequested();
            } while (clock.ElapsedMilliseconds < 3500);
            throw new InvalidOperationException("Netflix did not appear in the fixture window.");
        }

        private static void CloseTestTab(int port, Uri address)
        {
            var local = "http://127.0.0.1:" + port + "/json/";
            var client = new JavaScriptSerializer();
            var tabs = client.Deserialize<System.Collections.Generic.Dictionary<string, object>[]>(GetLocal(local + "list"));
            foreach (var tab in tabs)
            {
                Uri candidate;
                if (!Uri.TryCreate((string)tab["url"], UriKind.Absolute, out candidate) ||
                    !WebsiteNavigation.MatchesObservedPage(address, candidate)) continue;
                GetLocal(local + "close/" + Uri.EscapeDataString((string)tab["id"]));
                return;
            }
            throw new InvalidOperationException("The isolated Netflix tab was missing from the browser target list.");
        }

        private static string GetLocal(string uri)
        {
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Proxy = null;
            request.Timeout = 1500;
            request.ReadWriteTimeout = 1500;
            using (var response = request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream())) return reader.ReadToEnd();
        }

        private static byte[] MakeSpeech()
        {
            using (var voice = new SpeechSynthesizer())
            using (var stream = new MemoryStream())
            {
                voice.SetOutputToAudioStream(stream, new SpeechAudioFormatInfo(16000,
                    AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                voice.Speak("Oliver, open Netflix on my browser.");
                voice.SetOutputToNull();
                var samples = stream.ToArray();
                int first = 0, last = samples.Length;
                while (first < last && Math.Abs((int)BitConverter.ToInt16(samples, first)) <= 4) first += 2;
                while (last > first && Math.Abs((int)BitConverter.ToInt16(samples, last - 2)) <= 4) last -= 2;
                var trimmed = new byte[last - first];
                Buffer.BlockCopy(samples, first, trimmed, 0, trimmed.Length);
                return trimmed;
            }
        }

        private sealed class TimedPcm : MemoryStream
        {
            private readonly Stopwatch clock;
            private readonly CancellationToken stopping;
            public TimedPcm(byte[] speech, Stopwatch clock, CancellationToken stopping)
            {
                this.clock = clock;
                this.stopping = stopping;
                Write(new byte[900 * 32], 0, 900 * 32);
                Write(speech, 0, speech.Length);
                Write(new byte[900 * 32], 0, 900 * 32);
                Position = 0;
            }
            public override int Read(byte[] buffer, int offset, int count)
            {
                var wait = (int)((Position + count) / 32 - clock.ElapsedMilliseconds);
                if (wait > 0 && stopping.WaitHandle.WaitOne(wait)) stopping.ThrowIfCancellationRequested();
                return base.Read(buffer, offset, count);
            }
        }

        private static IntPtr WaitForWindow(int pid, string className)
        {
            var waiting = Stopwatch.StartNew();
            using (var process = Process.GetProcessById(pid))
            {
                do
                {
                    process.Refresh();
                    var window = className == null ? process.MainWindowHandle : FindWindow(className, "Daisy Native");
                    uint owner;
                    if (window != IntPtr.Zero && GetWindowThreadProcessId(window, out owner) != 0 && owner == pid)
                        return window;
                    Thread.Sleep(40);
                } while (!process.HasExited && waiting.ElapsedMilliseconds < 8000);
            }
            throw new InvalidOperationException("The expected test window did not start.");
        }

        private static Rect Bounds(IntPtr window)
        {
            Rect bounds;
            if (!GetWindowRect(window, out bounds)) throw new InvalidOperationException("Unable to measure the native pill.");
            return bounds;
        }

        private static void Send(IntPtr window, uint message)
        {
            IntPtr result;
            if (SendMessageTimeout(window, message, IntPtr.Zero, IntPtr.Zero, 2, 2000, out result) == IntPtr.Zero ||
                (message == 0x8001 && result == IntPtr.Zero))
                throw new InvalidOperationException("The native panel did not respond.");
        }
    }
}
