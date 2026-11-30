using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Oliver.Voice
{
    public static partial class DesktopConversationChecks
    {
        public static void Run()
        {
            CheckMediaLanguage();
            CheckUnavailableConnections();
            CheckInlineTurn();
            CheckRepeatedWake();
            CheckBackToBackActions();
            var controls = new Frames();
            var lifecycle = new List<string>();
            var spoken = new List<string>();
            var events = new Events(controls);
            using (var listener = new Speech())
            {
                new DesktopChannel(controls, events).RunConversation(listener, false,
                    (request, stopping) => new VoiceReply("Opening Calculator.", deferred =>
                    {
                        if (!spoken.Contains("Opening Calculator.") || listener.Open)
                            throw new InvalidOperationException("The action ran before the reply or while the mic was open.");
                        lifecycle.Add(request);
                        return null;
                    }),
                    () => lifecycle.Add("reset"),
                    (reply, stopping) =>
                    {
                        if (listener.Open) throw new InvalidOperationException("Microphone was open during readout.");
                        spoken.Add(reply);
                        return true;
                    }, null);
            }
            if (lifecycle.Count != 4 || lifecycle[0] != "reset" || lifecycle[1] != "reset" ||
                lifecycle[2] != "Open Calculator" || lifecycle[3] != "reset" ||
                spoken.Count != 2 || spoken[1] != "Okay." || events.ToString().Contains("Opening Calculator"))
                throw new InvalidOperationException("The conversation leaked a transcript or did not take two spoken turns.");
        }

        private static void CheckUnavailableConnections()
        {
            var conversation = new VoiceConversation(null);
            foreach (var question in new[] { "Put an alarm for two on my phone", "Set my phone alarm for two",
                         "Could you call Mom?", "Update the design goal in Notion", "Open Notion, then edit my goals" })
            {
                var reply = conversation.Reply(question, CancellationToken.None);
                if (reply.AfterSpeech != null || !reply.Speech.Contains("needs"))
                    throw new InvalidOperationException("An unavailable connection produced an action: " + question);
            }
        }

        private static void CheckInlineTurn()
        {
            var controls = new Frames(manual: false);
            var events = new Events(controls);
            using (var listener = new Speech(wake: true))
            {
                var acted = false;
                new DesktopChannel(controls, events).RunConversation(listener, true,
                    (request, stopping) =>
                    {
                        if (listener.Reads != 0 || request != "Can you open Calculator for me?")
                            throw new InvalidOperationException("The one-turn request opened a second capture before acting.");
                        acted = true;
                        return new VoiceReply("Opening Calculator.");
                    }, () => { }, (reply, stopping) => true,
                    () => "Can you open Calculator for me?");
                if (!acted || listener.Reads != 1)
                    throw new InvalidOperationException("The one-turn request never reached the action.");
            }
        }

        private static void CheckWakeAttemptsAcrossDroppedSilence()
        {
            var backlog = new AudioBacklog();
            long step = Stopwatch.Frequency / 50;
            long timestamp = Stopwatch.GetTimestamp();
            var speech = SineSamples(1000, 16);
            for (int i = 0; i < 12; i++, timestamp += step)
                backlog.Publish(speech, null, false, true, timestamp);
            timestamp += Stopwatch.Frequency;
            for (int i = 0; i < 5; i++, timestamp += step)
                backlog.Publish(speech, null, false, true, timestamp);
            for (int i = 0; i < 40; i++, timestamp += step)
                backlog.Publish(null, null, false, false, timestamp);
            var capture = new WakeAudio();
            using (var stream = new BacklogStream(backlog))
            {
                int frameBytes = InputEndpoint.FrameSamples * 2;
                var first = capture.ReadUtterance(stream, CancellationToken.None, addressed: true);
                var second = capture.ReadUtterance(stream, CancellationToken.None, addressed: true);
                if (first == null || first.Length != 12 * frameBytes ||
                    second == null || second.Length != 45 * frameBytes)
                    throw new InvalidOperationException("The wake receiver merged separated attempts or lost the second onset.");
            }
        }

        private static void CheckRepeatedWake()
        {
            var controls = new Frames(manual: false);
            var events = new Events(controls, conversations: 2);
            using (var listener = new RepeatedWake())
            {
                var commands = new List<string>();
                var completedActions = new List<string>();
                new DesktopChannel(controls, events).RunConversation(listener, true,
                    (request, stopping) =>
                    {
                        commands.Add(request);
                        return new VoiceReply("Okay.", token => { completedActions.Add(request); return "Done."; });
                    }, () => { }, (reply, stopping) => true);
                if (listener.Wakes != 2 || !string.Equals(string.Join(";", commands),
                    "Open Calculator;Open Notepad", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Expected two wakes and two commands. Heard " + listener.Wakes +
                        " wakes and these fixture commands: " + string.Join("; ", commands));
                if (completedActions.Count != 2 || !completedActions.SequenceEqual(commands))
                    throw new InvalidOperationException("A completed action prevented a second wake or ran more than once.");
            }
        }

        private static void CheckMediaLanguage()
        {
            foreach (var phrase in new[] { "Oliver play sunflower on YouTube on browser",
                         "I'd like to hear Sunflower in YouTube through Brave",
                         "In Brave, on YouTube, play Sunflower",
                         "Could you get Sunflower playing on YouTube?" })
            {
                var request = VoiceMediaIntent.Parse(phrase, MusicService.None);
                if (request == null || request.Count != 1 || request[0].Operation != MediaOperation.Play ||
                    request[0].Service != MusicService.YouTube ||
                    !string.Equals(request[0].Query, "Sunflower", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("A natural Sunflower request lost its title or destination.");
            }
            var youtube = VoiceMediaIntent.Parse("Oliver, open Brave, then open YouTube and play Moonlight Sonata.", MusicService.None);
            if (youtube == null || youtube.Count != 3 || youtube[0].Operation != MediaOperation.Brave ||
                youtube[1].Operation != MediaOperation.Open || youtube[2].Operation != MediaOperation.Play ||
                youtube[2].Service != MusicService.YouTube || youtube[2].Query != "Moonlight Sonata")
                throw new InvalidOperationException("YouTube playback lost its opening steps or search title.");
            var library = VoiceMediaIntent.Parse("Open Spotify and play this library", MusicService.None);
            if (library == null || library.Count != 2 || library[1].Service != MusicService.Spotify ||
                library[1].Operation != MediaOperation.Library || library[1].Query != "play")
                throw new InvalidOperationException("Spotify's library request did not include playback.");
            var unpunctuated = VoiceMediaIntent.Parse("open brave open youtube play moonlight sonata", MusicService.None);
            if (unpunctuated == null || unpunctuated.Count != 3 || unpunctuated[2].Operation != MediaOperation.Play)
                throw new InvalidOperationException("A speech transcript without punctuation lost a chained action.");
            var song = VoiceMediaIntent.Parse("Could you put on the song called And I Love Her?", MusicService.Spotify);
            if (song == null || song.Count != 1 || song[0].Query != "And I Love Her" || song[0].Service != MusicService.Spotify ||
                song[0].Operation != MediaOperation.Play)
                throw new InvalidOperationException("A follow-up lost its title or earlier music service.");
            var media = new VoiceMediaSession();
            var missing = media.Plan("Play this music on Spotify");
            var followUp = media.Plan("Bohemian Rhapsody");
            if (missing == null || missing.AfterSpeech != null || followUp == null || followUp.AfterSpeech == null ||
                !followUp.Speech.Contains("Spotify") || !followUp.Speech.Contains("Bohemian Rhapsody"))
                throw new InvalidOperationException("An unnamed song did not produce a spoken question and resolve its answer.");
            media.Reset();
            if (media.Plan("Bohemian Rhapsody") != null ||
                VoiceMediaIntent.Parse("Open Brave then delete files", MusicService.None) != null)
                throw new InvalidOperationException("The session retained an old request or accepted an unsupported chain.");

            var address = VoiceMediaDesktop.YouTubeResults("Rock & Roll");
            if (!MediaAccessibility.SamePage(new Uri("https://www.youtube.com/results?search_query=Rock+%26+Roll"), address) ||
                MediaAccessibility.SamePage(new Uri("https://www.youtube.com.example.com/results?search_query=Rock+%26+Roll"), address) ||
                MediaAccessibility.IsYouTubeVideo(new Uri("https://www.youtube.com/redirect?v=dQw4w9WgXcQ")) ||
                !MediaAccessibility.MatchesSpotifySearch("Search for Bohemian+Rhapsody | Spotify", "Bohemian Rhapsody") ||
                MediaAccessibility.MatchesSpotifySearch("Search for Bohemian+Rhapsody+Live | Spotify", "Bohemian Rhapsody"))
                throw new InvalidOperationException("The media target checks accepted a different page or rejected an expected one.");
            var named = new MediaTitle("Sunflower by Post Malone");
            if (named.YouTubeScore("Post Malone, Swae Lee - Sunflower (Official Music Video)") <= 0 ||
                named.YouTubeScore("Rex Orange County - Sunflower") != 0 ||
                named.YouTubeScore("Sunflower by Post Malone (Acoustic Cover)") != 0)
                throw new InvalidOperationException("Playback failed to verify the requested title, artist or version.");
            var greeting = new VoiceConversation(null).Reply("Hi Oliver", CancellationToken.None);
            if (greeting.AfterSpeech != null || !greeting.Speech.StartsWith("Hey, I'm here"))
                throw new InvalidOperationException("Oliver did not respond conversationally to a greeting.");
        }

        private sealed class Frames : TextReader
        {
            private readonly ConcurrentQueue<char> input;
            private readonly ManualResetEventSlim finished = new ManualResetEventSlim();
            public Frames(bool manual = true)
            {
                input = new ConcurrentQueue<char>(manual ? "{\"v\":1,\"type\":\"listen\"}\n" : "");
            }
            public void Finish() { finished.Set(); }
            public override int Read()
            {
                char value;
                if (input.TryDequeue(out value)) return value;
                if (!finished.Wait(5000)) throw new IOException("Conversation test timed out.");
                return -1;
            }
        }

        private sealed class Events : StringWriter
        {
            private readonly Frames controls;
            private int remaining;
            public Events(Frames controls, int conversations = 1)
            {
                this.controls = controls;
                remaining = conversations;
            }
            public override void WriteLine(string value)
            {
                base.WriteLine(value);
                if (value.Contains("\"type\":\"voice_ended\"") && --remaining == 0) controls.Finish();
            }
        }

        private sealed class RepeatedWake : IDesktopSpeech, IConversationInterruption
        {
            public int Wakes;
            private int reads;
            public void OpenMicrophone(bool automatic = true) { }
            public void CloseInput() { }
            public bool HeardWake(CancellationToken stopping)
            {
                if (!disconnected) { disconnected = true; throw new IOException("Fixture microphone disconnected."); }
                if (Wakes < 2) { Wakes++; return true; }
                stopping.WaitHandle.WaitOne();
                stopping.ThrowIfCancellationRequested();
                return false;
            }
            public string ReadRequest(CancellationToken stopping)
            {
                if (Wakes == 2) return "Oliver, open Notepad";
                return ++reads == 1 ? "Oliver." : "Open Calculator";
            }
            public string CaptureInterruption(string speaking, Action onSpeech, Action cutOff, CancellationToken stopping)
            {
                return null;
            }
            public void Dispose() { }
            private bool disconnected;
        }

        private sealed class Speech : IDesktopSpeech
        {
            private bool wake;
            private readonly bool wasWake;
            public int Reads;
            public bool Open;
            public Speech(bool wake = false) { this.wake = wasWake = wake; }
            public void OpenMicrophone(bool automatic = true) { Open = true; }
            public void CloseInput() { Open = false; }
            public bool HeardWake(CancellationToken stopping)
            {
                if (wake) { wake = false; return true; }
                stopping.WaitHandle.WaitOne();
                stopping.ThrowIfCancellationRequested();
                return false;
            }
            public string ReadRequest(CancellationToken stopping)
            {
                return ++Reads == 1 && !wasWake ? "Open Calculator" : "Stop listening.";
            }
            public void Dispose() { }
        }
    }
}
