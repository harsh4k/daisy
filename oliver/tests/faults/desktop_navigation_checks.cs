using System;
using System.Collections.Generic;
using System.Threading;

namespace Oliver.Voice
{
    public static class DesktopNavigationChecks
    {
        public static void Run()
        {
            CheckBrowserTabResolution();
            CheckAppSwitchingAndNaturalConversation();
            CheckOliverBrainAndToolValidation();
            CheckSteamValidationAndConversation();
            CheckGreetingsAddressStrippingAndRouting();
        }

        private static void CheckBrowserTabResolution()
        {
            BrowserTabVoice.Request request;
            if ((request = BrowserTabVoice.Resolve("Could you switch to the next tab in Brave, please?")) == null ||
                request.Browser != "brave" || request.Relative != 1 ||
                (request = BrowserTabVoice.Resolve("Go back one tab")) == null || request.Relative != -1 ||
                (request = BrowserTabVoice.Resolve("Go to the last tab in Brave")) == null || request.Number != -1 ||
                (request = BrowserTabVoice.Resolve("Switch to tab number three in Chrome")) == null || request.Number != 3 ||
                (request = BrowserTabVoice.Resolve("Switch to the second tab in Brave")) == null || request.Number != 2 ||
                (request = BrowserTabVoice.Resolve("Switch to the ChatGPT tab in Edge")) == null || request.Title != "ChatGPT" ||
                BrowserTabVoice.Resolve("Explain how to switch tabs") != null)
                throw new InvalidOperationException("Natural browser tab requests did not resolve safely.");
            if (!BrowserTabVoice.Plan("Could you bring up my browser?").Speech.Contains("browser") ||
                !BrowserTabVoice.Plan("Open Brave").Speech.Contains("Brave"))
                throw new InvalidOperationException("Browser launch did not route to the browser controller.");
            if (!BrowserSiteNavigation.MatchesTabTitle("Project Roadmap - GitHub - Brave", "GitHub") ||
                BrowserSiteNavigation.MatchesTabTitle("New Tab - Brave", "GitHub"))
                throw new InvalidOperationException("Accessible tab title matching accepted or rejected the wrong tab.");
            foreach (var naturalTab in new[] { "switch tab", "switch tabs", "change the tab", "move to the next tab", "Hey Oliver, flip tabs real quick" })
            {
                var r = BrowserTabVoice.Resolve(naturalTab);
                if (r == null || r.Relative != 1)
                    throw new InvalidOperationException("Natural tab switch failed to resolve: " + naturalTab);
            }
            if ((request = BrowserTabVoice.Resolve("open the GitHub tab")) == null || request.Title != "GitHub" ||
                (request = BrowserTabVoice.Resolve("go back to the previous tab")) == null || request.Relative != -1)
                throw new InvalidOperationException("Natural named/previous tab switch failed.");
        }

        private static void CheckAppSwitchingAndNaturalConversation()
        {
            var brave = new DesktopWindows.AppWindow(new IntPtr(101), "brave", "Brave", "Home - Brave");
            var spotify = new DesktopWindows.AppWindow(new IntPtr(202), "Spotify", "Spotify", "Liked Songs - Spotify");
            var notion = new DesktopWindows.AppWindow(new IntPtr(303), "Notion", "Notion", "Workspace - Notion");
            var code = new DesktopWindows.AppWindow(new IntPtr(404), "Code", "Visual Studio Code", "Oliver - Visual Studio Code");
            var windows = new List<DesktopWindows.AppWindow> { brave, spotify, notion, code };
            var active = brave.Handle;
            var switched = new List<IntPtr>();
            var switcher = new AppSwitchVoice(
                () => windows,
                () => active,
                (h, _) => { switched.Add(h); active = h; return true; },
                _ => null);

            // Repeated "switch to the next app" cycles through all open apps instead of ping-ponging between 2.
            var r1 = switcher.Plan("switch to the next app").AfterSpeech(CancellationToken.None);
            var r2 = switcher.Plan("next app").AfterSpeech(CancellationToken.None);
            var r3 = switcher.Plan("switch apps").AfterSpeech(CancellationToken.None);
            if (!r1.Contains("Spotify") || !r2.Contains("Notion") || !r3.Contains("Visual Studio Code"))
                throw new InvalidOperationException("Next-app cycling did not walk all open apps: " + r1 + " | " + r2 + " | " + r3);

            // "switch back" returns to the prior app (Notion).
            var back = switcher.Plan("switch back").AfterSpeech(CancellationToken.None);
            if (!back.Contains("Notion") || active != notion.Handle)
                throw new InvalidOperationException("Switch back did not return to prior app: " + back);

            // Direct app-to-app natural phrases ("from Brave to Spotify", "Spotify to Notion", "go to VS Code").
            var toSpotify = switcher.Plan("switch from Notion to Spotify").AfterSpeech(CancellationToken.None);
            var toBrave = switcher.Plan("move to Brave").AfterSpeech(CancellationToken.None);
            var toCode = switcher.Plan("go to VS Code").AfterSpeech(CancellationToken.None);
            if (!toSpotify.Contains("Spotify") || !toBrave.Contains("Brave") || !toCode.Contains("Visual Studio Code"))
                throw new InvalidOperationException("Direct app-to-app switching failed: " + toSpotify + " | " + toBrave + " | " + toCode);

            // Must not hijack browser tabs or chained media commands.
            if (switcher.Plan("switch to the next tab") != null ||
                switcher.Plan("Open Brave, then open YouTube and play music") != null)
                throw new InvalidOperationException("App switcher hijacked a tab or chained media command.");

            // Conversational turns return natural replies instead of robotic errors.
            var convo = new VoiceConversation(null, new DesktopSystemControls(new StubSystem(() => { }), () => 100),
                new LoomVoiceStatus((q, a, m, s) => "Loom ok."), new SteamVoiceGames(() => new SteamVoiceGames.Game[0], () => true, _ => true), switcher);
            if (!convo.Reply("Can you hear me?", CancellationToken.None).Speech.Contains("hear you") ||
                !convo.Reply("How's it going?", CancellationToken.None).Speech.Contains("work on") ||
                !convo.Reply("Who are you?", CancellationToken.None).Speech.Contains("Oliver") ||
                !convo.Reply("What time is it?", CancellationToken.None).Speech.StartsWith("It's ") ||
                !convo.Reply("Okay", CancellationToken.None).Speech.Contains("listening"))
                throw new InvalidOperationException("Conversational replies failed natural check.");
        }

        private static void CheckOliverBrainAndToolValidation()
        {
            // Verify speech cleaning strips markdown/fences and validates only authorized tools.
            var spoken = LocalOllamaBrain.ParseDecision("**Deadlocks** happen when `two` tasks wait on each other.");
            if (spoken == null || spoken.Proposal != null || spoken.SpokenReply.Contains("*") || spoken.SpokenReply.Contains("`"))
                throw new InvalidOperationException("Brain speech cleaner leaked markdown into spoken reply.");
            var validTool = LocalOllamaBrain.ParseDecision("```json\n{\"tool\":\"switch_app\",\"target\":\"Spotify\"}\n```");
            if (validTool == null || validTool.Proposal == null || validTool.Proposal.Tool != "switch_app" || validTool.Proposal.Target != "Spotify")
                throw new InvalidOperationException("Brain failed to parse authorized switch_app tool proposal.");
            if (LocalOllamaBrain.ParseDecision("{\"tool\":\"shutdown\"}") != null ||
                LocalOllamaBrain.ParseDecision("{\"tool\":\"shell\",\"target\":\"calc\"}") != null ||
                LocalOllamaBrain.ParseDecision("{\"tool\":\"switch_app\",\"target\":\"\"}") != null)
                throw new InvalidOperationException("Brain accepted an unauthorized or empty tool proposal.");

            // Verify VoiceConversation executes brain Q&A and validated tools, and caps fallbacks.
            var spotify = new DesktopWindows.AppWindow(new IntPtr(202), "Spotify", "Spotify", "Liked Songs - Spotify");
            var brave = new DesktopWindows.AppWindow(new IntPtr(101), "brave", "Brave", "Home - Brave");
            var active = brave.Handle;
            var switcher = new AppSwitchVoice(() => new List<DesktopWindows.AppWindow> { brave, spotify }, () => active,
                (h, _) => { active = h; return true; }, _ => null);
            var stubBrain = new StubBrain(text =>
            {
                if (text.Contains("deadlock")) return new BrainDecision("A deadlock is when two tasks block waiting on each other.");
                if (text.Contains("put Spotify on screen")) return new BrainDecision(null, new BrainToolProposal { Tool = "switch_app", Target = "Spotify" });
                return null;
            });
            var convo = new VoiceConversation(null, new DesktopSystemControls(new StubSystem(() => { }), () => 100),
                new LoomVoiceStatus((q, a, m, s) => "Loom ok."), new SteamVoiceGames(() => new SteamVoiceGames.Game[0], () => true, _ => true),
                switcher, stubBrain);

            var qa = convo.Reply("Explain what a deadlock is in simple words", CancellationToken.None);
            if (qa.IsFallback || qa.AfterSpeech != null || !qa.Speech.Contains("deadlock"))
                throw new InvalidOperationException("Brain conversational Q&A did not answer naturally.");
            var tool = convo.Reply("Yo put Spotify on screen", CancellationToken.None);
            if (tool.AfterSpeech == null || !tool.AfterSpeech(CancellationToken.None).Contains("Spotify") || active != spotify.Handle)
                throw new InvalidOperationException("Brain tool proposal did not execute verified app switch.");
            var fallback = convo.Reply("zzzzzz", CancellationToken.None);
            if (!fallback.IsFallback)
                throw new InvalidOperationException("Unrecognized offline fallback was not marked IsFallback.");

            // Reported field phrases & deliberately wrong model proposals must schedule zero actions.
            var antigravity = new DesktopWindows.AppWindow(new IntPtr(505), "Antigravity", "Antigravity", "Oliver live voice example - Antigravity");
            var notion = new DesktopWindows.AppWindow(new IntPtr(606), "Notion", "Notion", "Example Notes - Notion");
            var safeSwitch = new AppSwitchVoice(() => new List<DesktopWindows.AppWindow> { antigravity, notion }, () => antigravity.Handle,
                (h, _) => { throw new InvalidOperationException("Unexpected window activation!"); },
                _ => { throw new InvalidOperationException("Unexpected Start-menu launch!"); });
            var rogueBrain = new StubBrain(text => new BrainDecision(null, new BrainToolProposal { Tool = "switch_app", Target = "Notion" }));
            var safeConvo = new VoiceConversation(null, new DesktopSystemControls(new StubSystem(() => { }), () => 100),
                new LoomVoiceStatus((q, a, m, s) => "Loom ok."), new SteamVoiceGames(() => new SteamVoiceGames.Game[0], () => true, _ => true),
                safeSwitch, rogueBrain);
            foreach (var phrase in new[] { "Oliver, can you hear me?", "Can you hear me now?", "Give me an example", "Show me an example", "Explain that simpler" })
            {
                var r = safeConvo.Reply(phrase, CancellationToken.None);
                if (r.AfterSpeech != null)
                    throw new InvalidOperationException("Ordinary conversational phrase scheduled an action: " + phrase);
            }

            // MicBandMeter reports silence as zeros and speech-band tones as non-zero 7-band CSV.
            var meter = new MicBandMeter();
            var tone = new byte[InputEndpoint.FrameSamples * 2];
            for (int i = 0; i < InputEndpoint.FrameSamples; i++)
            {
                short v = (short)(Math.Sin(2.0 * Math.PI * 1100.0 * i / 16000.0) * 6000);
                tone[i * 2] = (byte)(v & 255);
                tone[i * 2 + 1] = (byte)(v >> 8);
            }
            string bands = null;
            for (int f = 0; f < 6 && bands == null; f++) { Thread.Sleep(20); bands = meter.Measure(tone, true, false); }
            if (bands == null || bands == "0,0,0,0,0,0,0" || bands.Split(',').Length != 7)
                throw new InvalidOperationException("MicBandMeter failed to report bounded 7-band speech energy: " + bands);
        }

        private sealed class StubBrain : IOliverBrain
        {
            private readonly Func<string, BrainDecision> handler;
            public StubBrain(Func<string, BrainDecision> handler) { this.handler = handler; }
            public BrainDecision Think(string userText, string activeApp, IList<string> openApps, CancellationToken stopping) { return handler(userText); }
            public void Reset() { }
        }

        private static void CheckSteamValidationAndConversation()
        {
            var game = SteamVoiceGames.ReadInstalledGame("\"AppState\" {\"appid\" \"123\" \"name\" \"Forza Horizon 4\" " +
                "\"StateFlags\" \"4\" \"installdir\" \"ForzaHorizon4\" \"other\" { \"appid\" \"999\" }}", "appmanifest_123.acf");
            if (game == null || game.Id != 123 || game.Name != "Forza Horizon 4" ||
                SteamVoiceGames.ReadInstalledGame("\"AppState\" {\"appid\" \"123\" \"name\" \"Fake Game\" " +
                    "\"StateFlags\" \"4\" \"installdir\" \"..\\\\outside\"}", "appmanifest_123.acf") != null ||
                SteamVoiceGames.ReadInstalledGame("\"AppState\" {\"appid\" \"123\" \"name\" \"Broken\" \"StateFlags\" \"4\" \"installdir\" \"Ok\"", "appmanifest_123.acf") != null ||
                SteamVoiceGames.ReadInstalledGame("\"AppState\" {\"appid\" \"123\" \"name\" \"Mismatch\" \"StateFlags\" \"4\" \"installdir\" \"Ok\"}", "appmanifest_999.acf") != null ||
                SteamVoiceGames.ReadInstalledGame("\"AppState\" {\"appid\" \"123\" \"name\" \"NotInstalled\" \"StateFlags\" \"2\" \"installdir\" \"Ok\"}", "appmanifest_123.acf") != null)
                throw new InvalidOperationException("Steam accepted an invalid/uninstalled manifest or lost the installed game's identity.");

            var played = new List<uint>();
            var games = new List<SteamVoiceGames.Game>
            {
                game,
                new SteamVoiceGames.Game(456, "Forza Horizon 5", "ForzaHorizon5"),
            };
            var steam = new SteamVoiceGames(() => games, () => true, id => { played.Add(id); return true; });
            var open = steam.Plan("Open my Steam library please");
            if (open == null || !open.AfterSpeech(CancellationToken.None).Contains("play") || played.Count != 0)
                throw new InvalidOperationException("Opening Steam did not ask what to play.");
            var ambiguous = steam.Plan("Forza");
            if (ambiguous == null || ambiguous.AfterSpeech != null ||
                !ambiguous.Speech.Contains("Forza Horizon 4") || !ambiguous.Speech.Contains("Forza Horizon 5"))
                throw new InvalidOperationException("Ambiguous Steam titles did not ask which game.");
            var play = steam.Plan("Forza Horizon four");
            if (play == null || play.AfterSpeech(CancellationToken.None) != null || played.Count != 1 || played[0] != 123)
                throw new InvalidOperationException("Steam did not launch the confirmed installed game ID.");

            // Verify uninstalled removal between Plan and AfterSpeech refuses launch.
            var removedCheck = steam.Plan("Play Forza Horizon 5 on Steam");
            games.RemoveAt(1);
            if (removedCheck == null || !removedCheck.AfterSpeech(CancellationToken.None).Contains("no longer installed") || played.Count != 1)
                throw new InvalidOperationException("Steam launched an app ID that was no longer installed.");

            steam.Plan("Open Steam");
            steam.Reset();
            if (steam.Plan("Forza Horizon 4") != null || steam.Plan("Open Notepad") != null || played.Count != 1)
                throw new InvalidOperationException("Steam follow-up intent leaked into a new conversation.");
        }

        private static void CheckGreetingsAddressStrippingAndRouting()
        {
            if (DesktopChannel.WithoutAddress("Oliver, open Brave") != "open Brave" ||
                DesktopChannel.WithoutAddress("Hey Oliver, switch to the next tab") != "switch to the next tab" ||
                DesktopChannel.WithoutAddress("Oliver.") != "" ||
                DesktopChannel.WithoutAddress("I mentioned Oliver to Alex") != "I mentioned Oliver to Alex" ||
                DesktopChannel.WithoutAddress("Hi Oliver") != "Hi Oliver" ||
                DesktopChannel.WithoutAddress("Good morning, Oliver") != "Good morning, Oliver")
                throw new InvalidOperationException("In-session Oliver address stripping altered unaddressed speech or greetings.");

            var powerCalls = 0;
            var sys = new DesktopSystemControls(new StubSystem(() => powerCalls++), () => 100);
            var loom = new LoomVoiceStatus((q, a, m, s) => "Loom ok.");
            var steam = new SteamVoiceGames(() => new[] { new SteamVoiceGames.Game(10, "Hades", "Hades") }, () => true, _ => true);
            var convo = new VoiceConversation(null, sys, loom, steam);

            foreach (var g in new[] { "Good morning", "Good afternoon, Oliver", "Good evening!" })
            {
                var gr = convo.Reply(g, CancellationToken.None);
                if (gr.AfterSpeech != null || !gr.Speech.Contains("What would you like to work on?"))
                    throw new InvalidOperationException("Greeting routed to an external action or lost concise opener: " + g);
            }

            // Pending power request in VoiceConversation is disarmed immediately by an unrelated command.
            var askShut = convo.Reply("Shut down my laptop.", CancellationToken.None);
            var openBrave = convo.Reply("Open Brave.", CancellationToken.None);
            var lateConfirm = convo.Reply("Confirm shutdown.", CancellationToken.None);
            if (!askShut.Speech.Contains("confirm") || !openBrave.Speech.Contains("Brave") ||
                !lateConfirm.Speech.Contains("no matching power request") || powerCalls != 0)
                throw new InvalidOperationException("Conversation routing failed to disarm pending power confirmation.");

            // Steam follow-up and correction through VoiceConversation.
            convo.Reply("Open Steam", CancellationToken.None).AfterSpeech(CancellationToken.None);
            var hades = convo.Reply("Actually, Hades", CancellationToken.None);
            if (!hades.Speech.Contains("Hades") || hades.AfterSpeech == null)
                throw new InvalidOperationException("Steam correction did not resolve through VoiceConversation.");
            convo.Reset();
            if (convo.Reply("Hades", CancellationToken.None).AfterSpeech != null)
                throw new InvalidOperationException("VoiceConversation.Reset did not clear Steam state.");
        }

        private sealed class StubSystem : IDesktopSystem
        {
            private readonly Action onPower;
            public StubSystem(Action onPower) { this.onPower = onPower; }
            public int? AdjustVolume(int level, bool relative, CancellationToken stopping) { return 50; }
            public bool Mute(bool mute, CancellationToken stopping) { return true; }
            public int? AdjustBrightness(int level, bool relative, CancellationToken stopping) { return 70; }
            public bool PowerOff(DesktopPowerAction action, CancellationToken stopping) { onPower(); return true; }
        }
    }
}
