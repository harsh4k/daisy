using System;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    internal sealed class VoiceReply
    {
        public readonly string Speech;
        public readonly Func<CancellationToken, string> AfterSpeech;
        public readonly string CompletedSummary;
        public readonly bool IsFallback;
        public VoiceReply(string speech, Func<CancellationToken, string> afterSpeech = null, string completedSummary = null, bool isFallback = false)
        {
            Speech = speech;
            AfterSpeech = afterSpeech;
            CompletedSummary = completedSummary;
            IsFallback = isFallback;
        }
    }

    internal sealed class VoiceConversation
    {
        private static readonly Regex Stop = new Regex(
            @"\A(?:oliver[ ,]+)?(?:stop(?: listening| talking)?|shut up|be quiet|quiet|cancel|go to sleep|that['’]?s (?:all|it)|i['’]?m done|goodbye)(?:,? (?:oliver|thanks|thank you))?[.!?]?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex TimedGreeting = new Regex(
            @"\A(?:good (?<period>morning|afternoon|evening))(?:[ ,]+oliver)?[.!?]*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Greeting = new Regex(
            @"\A(?:(?:hi|hey|hello|yo)(?: there)?(?:[ ,]+oliver)?|" +
            @"(?:(?:hey|hi|hello)[ ,]+)?(?:oliver[ ,]+)?(?:are you there|how are you(?: doing)?|how['’]?s it going|what['’]?s up|what['’]?s going on|you good))[.!?]*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Thanks = new Regex(@"\A(?:thanks|thank you|appreciate it)(?:[ ,]+(?:oliver|man|buddy))?[.!?]*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex HearCheck = new Regex(
            @"\A(?:(?:hey|hi|hello|okay|ok)[ ,]+)?(?:oliver[ ,]+)?(?:can you hear me|do you hear me|are you listening|you listening|are you there|testing(?: one two three)?|mic check)(?:[ ,]+(?:now|clearly|okay|oliver))*[.!?]*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex FollowUpExplain = new Regex(
            @"\A(?:(?:can|could|would) you )?(?:please )?(?:(?:give|show) me an? example(?: of (?:that|it))?|explain (?:that|it) (?:more simply|simpler|again))(?:[ ,]+please)?[.!?]*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Acknowledgement = new Regex(
            @"\A(?:okay|ok|alright|cool|nice|awesome|great|got it|sounds good|perfect)(?:[ ,]+oliver)?[.!?]*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Correction = new Regex(@"\A(?:wait|actually|hold on)[, .!]+\s*(?=\S)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private readonly DesktopActions actions;
        private readonly DesktopSystemControls systemControls;
        private readonly LoomVoiceStatus loom;
        private readonly SteamVoiceGames steam;
        private readonly AppSwitchVoice appSwitch;
        private readonly IOliverBrain brain;
        private bool hasAnswer;
        private readonly VoiceDictation dictation = new VoiceDictation();
        private readonly VoiceMediaSession media = new VoiceMediaSession();
        private readonly VoiceDownloadStatus downloads = new VoiceDownloadStatus();
        private readonly WebsiteNavigation websites = new WebsiteNavigation();

        public VoiceConversation(DesktopActions actions, IOliverBrain brain = null)
            : this(actions, new DesktopSystemControls(), new LoomVoiceStatus(), new SteamVoiceGames(), new AppSwitchVoice(), brain) { }

        internal VoiceConversation(DesktopActions actions, DesktopSystemControls systemControls,
            LoomVoiceStatus loom, SteamVoiceGames steam, AppSwitchVoice appSwitch = null, IOliverBrain brain = null)
        {
            this.actions = actions;
            this.systemControls = systemControls ?? new DesktopSystemControls();
            this.loom = loom ?? new LoomVoiceStatus();
            this.steam = steam ?? new SteamVoiceGames();
            this.appSwitch = appSwitch ?? new AppSwitchVoice();
            this.brain = brain;
        }

        public void Reset()
        {
            systemControls.Reset();
            loom.Reset();
            steam.Reset();
            appSwitch.Reset();
            if (brain != null) brain.Reset();
            hasAnswer = false;
            dictation.Reset();
            media.Reset();
            downloads.Reset();
            websites.Reset();
        }

        public static bool IsStop(string text) { return Stop.IsMatch((text ?? "").Trim()); }
        internal static bool IsCorrection(string text) { return Correction.IsMatch(text ?? ""); }
        public static bool IsPause(string text)
        {
            return Regex.IsMatch((text ?? "").Trim(), @"\A(?:wait|hold on|one (?:second|moment))[.!?]*\z", RegexOptions.IgnoreCase);
        }

        public VoiceReply Reply(string text, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            var correction = Correction.Match(text ?? "");
            if (correction.Success)
            {
                dictation.CancelPending();
                text = text.Substring(correction.Length);
            }
            VoiceReply turn;
            try
            {
                if (HearCheck.IsMatch(text ?? ""))
                {
                    hasAnswer = false;
                    VoiceTelemetry.Mark("route", "mic_check");
                    return new VoiceReply("Yes, I can hear you.");
                }
                if (FollowUpExplain.IsMatch(text ?? ""))
                {
                    VoiceTelemetry.Mark("route", "qa");
                    return hasAnswer ? AskBrain(text, stopping) ?? new VoiceReply("Could you repeat the topic?")
                        : new VoiceReply("What would you like an example or explanation of?");
                }
                if (dictation.IsAwaitingBody(text))
                {
                    systemControls.Reset();
                    turn = dictation.Plan(text);
                }
                else
                {
                    // Route specific system, status, browser-tab, Steam and app-switching intents before web/app launch.
                    turn = systemControls.Plan(text)
                        ?? ExternalVoiceAvailability.Plan(text)
                        ?? loom.Plan(text)
                        ?? DesktopWindowClose.Plan(text)
                        ?? BrowserTabVoice.Plan(text)
                        ?? steam.Plan(text)
                        ?? appSwitch.Plan(text)
                        ?? downloads.Plan(text)
                        ?? media.Plan(text)
                        ?? websites.Plan(text)
                        ?? dictation.Plan(text);
                }
                if (turn == null)
                {
                    var draft = DesktopDraft.Parse(text, localApps: true);
                    if (draft != null) turn = PlanAction(draft);
                }
                if (turn == null)
                    turn = SocialReply(text);
                if (turn == null)
                    turn = AskBrain(text, stopping);
                if (turn == null)
                    turn = new VoiceReply("I didn't catch that. Say it again, or ask me a question or task.", isFallback: true);
            }
            catch (InvalidOperationException)
            {
                return new VoiceReply("I couldn't complete that on Windows. Try again.", isFallback: true);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return new VoiceReply("Windows couldn't open that.", isFallback: true);
            }
            stopping.ThrowIfCancellationRequested();
            return turn;
        }

        private VoiceReply AskBrain(string text, CancellationToken stopping)
        {
            if (brain == null) return null;
            var decision = brain.Think(text, DesktopWindows.ForegroundApp(), OpenAppNames(), stopping);
            if (decision == null) return null;
            var proposal = decision.Proposal;
            if (proposal == null)
            {
                hasAnswer = !string.IsNullOrWhiteSpace(decision.SpokenReply);
                if (hasAnswer) VoiceTelemetry.Mark("route", "qa");
                return hasAnswer ? new VoiceReply(decision.SpokenReply) : null;
            }
            VoiceTelemetry.Mark("route", "proposed_action");
            if (proposal.Tool != "switch_app" || !LocalOllamaBrain.WantsWindowFocus(text) ||
                string.IsNullOrWhiteSpace(proposal.Target) ||
                !Regex.IsMatch(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(proposal.Target) +
                    @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase))
            {
                VoiceTelemetry.Mark("route", "denied_action");
                return new VoiceReply("Could you rephrase that?", isFallback: true);
            }
            VoiceTelemetry.Mark("route", "allowed_action");
            return appSwitch.Plan("switch to " + proposal.Target);
        }

        private static VoiceReply SocialReply(string text)
        {
            var phrase = Regex.Replace(text ?? "", @"\s+", " ").Trim();
            var timed = TimedGreeting.Match(phrase);
            if (timed.Success)
            {
                var period = timed.Groups["period"].Value.ToLowerInvariant();
                return new VoiceReply("Good " + period + ". What would you like to work on?");
            }
            if (Greeting.IsMatch(phrase))
                return new VoiceReply("Hey, I'm here. What would you like to work on?");
            if (Thanks.IsMatch(phrase)) return new VoiceReply("You're welcome.");
            if (Acknowledgement.IsMatch(phrase)) return new VoiceReply("Alright, I'm still listening.");
            if (Regex.IsMatch(phrase, @"\b(?:who are you|what['’]?s your name|introduce yourself)\b", RegexOptions.IgnoreCase))
                return new VoiceReply("I'm Oliver, your desktop voice assistant.");
            if (Regex.IsMatch(phrase, @"\b(?:what can you (?:do|see)|how can you help)\b", RegexOptions.IgnoreCase))
                return new VoiceReply("I can answer questions, switch apps or browser tabs, open and close apps, check Loom and client mail, adjust volume or brightness, play music, and draft messages.");
            if (Regex.IsMatch(phrase, @"\b(?:what(?:['’]?s| is) the time|what time is it)\b", RegexOptions.IgnoreCase))
                return new VoiceReply("It's " + DateTime.Now.ToString("h:mm tt") + ".");
            if (Regex.IsMatch(phrase, @"\b(?:what(?:['’]?s| is) (?:the date|today['’]?s date)|what day is it)\b", RegexOptions.IgnoreCase))
                return new VoiceReply("Today is " + DateTime.Now.ToString("dddd, MMMM d") + ".");
            if (Regex.IsMatch(phrase, @"\A(?:what|which) (?:app|window) is (?:active|in front|focused|open right now)\b",
                RegexOptions.IgnoreCase))
            {
                var app = DesktopWindows.ForegroundApp();
                return new VoiceReply(app == null ? "I couldn't identify the active app." : app + " is in front.");
            }
            if (Regex.IsMatch(phrase, @"\b(?:what|which) (?:apps|windows) (?:are open|do i have open)\b", RegexOptions.IgnoreCase))
                return new VoiceReply(DescribeOpenApps());
            return null;
        }

        private static System.Collections.Generic.List<string> OpenAppNames()
        {
            var names = new System.Collections.Generic.List<string>();
            foreach (var w in DesktopWindows.SwitchableWindows())
            {
                if (!string.IsNullOrWhiteSpace(w.DisplayName) && !names.Contains(w.DisplayName))
                    names.Add(w.DisplayName);
                if (names.Count == 8) break;
            }
            return names;
        }

        private static string DescribeOpenApps()
        {
            var names = OpenAppNames();
            if (names.Count > 5) names = names.GetRange(0, 5);
            if (names.Count == 0) return "I don't see any open app windows right now.";
            if (names.Count == 1) return "Only " + names[0] + " is open right now.";
            if (names.Count == 2) return "You have " + names[0] + " and " + names[1] + " open.";
            return "You have " + string.Join(", ", names.GetRange(0, names.Count - 1).ToArray()) + ", and " + names[names.Count - 1] + " open.";
        }

        private VoiceReply PlanApp(LocalDesktopApp app)
        {
            return new VoiceReply("Opening " + app.Name + ".", stopping =>
            {
                stopping.ThrowIfCancellationRequested();
                switch (app.LaunchDetailed(stopping))
                {
                    case AppLaunchResult.Foregrounded:
                        dictation.AllowCurrentApplication(app.Name);
                        return null;
                    case AppLaunchResult.OpenedInBackground:
                        dictation.AllowCurrentApplication(app.Name);
                        return app.Name + " is open, though Windows kept the current window in front.";
                    default:
                        return "Windows couldn't open " + app.Name + ".";
                }
            }, app.Name + " opened.");
        }

        private VoiceReply PlanAction(DesktopDraft draft)
        {
            if (draft.App != null) return PlanApp(draft.App);
            if (draft.Action == "claude_site")
                return new VoiceReply("Opening Claude.", stopping =>
                {
                    actions.Execute(draft, draft.Text, Guid.NewGuid(), stopping);
                    dictation.UseClaude();
                    return null;
                }, "Claude opened.");
            return new VoiceReply("I'll ask Claude.", stopping =>
                ShortReply(actions.Execute(draft, draft.Text, Guid.NewGuid(), stopping)));
        }

        private static string ShortReply(string text)
        {
            text = Regex.Replace(text ?? "", @"\s+", " ").Trim();
            if (text.Length == 0) return "Could you say that another way?";
            if (text.Length <= 320) return text;
            var cut = text.LastIndexOfAny(new[] { '.', '!', '?' }, 319, 250);
            if (cut >= 0) return text.Substring(0, cut + 1);
            cut = text.LastIndexOf(' ', 319);
            return text.Substring(0, cut > 0 ? cut : 319) + ".";
        }
    }
}
