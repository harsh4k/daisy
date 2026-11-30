using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    internal sealed class VoiceDictation
    {
        private const string Prefix = @"\A(?:oliver[ ,]+)?(?:(?:can|could|would) you )?(?:please )?";
        private const string Chat = @"(?<target>discord|whats\s*app)";
        private const string Start = @"(?:open|start|launch|pull up|bring up|switch to) ";
        private static readonly Regex Draft = Pattern(Prefix +
            @"(?:type|dictate|write|draft)\b(?: (?:this|a prompt|a message|a reply|a note))?" +
            @"(?: (?:in|into|for|on) (?<target>claude|discord|whats\s*app))?" +
            @"(?:\s*[,:]\s*|\s+(?:saying|that says)\s+|\s+)?(?<text>.*)\z");
        private static readonly Regex OpenClaude = Pattern(Prefix + Start + @"claude[.!?]?\z");
        private static readonly Regex ClaudeDraft = Pattern(Prefix +
            @"(?:open|start|launch) claude,? and (?:then )?(?:(?:write|draft) (?:a )?prompt|(?:type|dictate))" +
            @"(?:\s*[:,]\s*|\s+(?:saying|that says)\s+|\s+)?(?<text>.*)\z");
        private static readonly Regex ChatDraft = Pattern(Prefix +
            @"(?:write|draft|type) (?:a )?" + Chat + @" (?:message|reply)\b" +
            @"(?:\s*[:,]\s*|\s+(?:saying|that says)\s+|\s+)?(?<text>.*)\z");
        private static readonly Regex OpenChatDraft = Pattern(Prefix + Start + Chat +
            @"(?: app)?,? (?:and (?:then )?|then )?(?:write|draft|type|dictate)\b(?: (?:a|the|my) (?:message|reply))?" +
            @"(?:\s*[,:]\s*|\s+(?:saying|that says)\s+|\s+)?(?<text>.*)\z");
        private static readonly Regex NewAction = Pattern(Prefix +
            @"(?:open|close|search|find|switch|go to|play|call|set|stop|cancel|show|tell me)\b");
        private string target;
        private string waiting;
        private VerifiedComposer prepared;

        public void Reset() { target = null; CancelPending(); }
        public void CancelPending() { waiting = null; prepared = null; }
        public bool IsAwaitingBody(string text)
        {
            return waiting != null && !string.IsNullOrWhiteSpace(text) && text.Length <= 3200 && !NewAction.IsMatch(text);
        }
        public void AllowCurrentApplication(string name)
        {
            target = string.Equals(name, "WhatsApp", StringComparison.OrdinalIgnoreCase) ? "whatsapp"
                : string.Equals(name, "Discord", StringComparison.OrdinalIgnoreCase) ? "discord" : null;
        }
        public void UseClaude() { target = "claude"; }

        public VoiceReply Plan(string text)
        {
            if (text.Length > 3200) return null;
            var addressed = DiscordDraftRequest.Parse(text);
            if (addressed != null) return PlanAddressedDiscord(addressed);
            var combined = ClaudeDraft.Match(text);
            if (combined.Success)
            {
                var content = VoiceDraftFormatting.Format(combined.Groups["text"].Value);
                return PlanClaude(content, dictateNext: content.Length == 0);
            }
            if (OpenClaude.IsMatch(text)) return PlanClaude();
            var opening = OpenChatDraft.Match(text);
            if (opening.Success)
            {
                var destination = Destination(opening);
                var content = VoiceDraftFormatting.Format(opening.Groups["text"].Value);
                return OpenAndDraft(destination, content);
            }
            var message = ChatDraft.Match(text);
            if (message.Success)
            {
                var destination = Destination(message);
                var messageWords = VoiceDraftFormatting.Format(message.Groups["text"].Value);
                if (Regex.IsMatch(messageWords, @"\Ato\s+", RegexOptions.IgnoreCase))
                    return new VoiceReply("Open that person's chat first, then tell me the message.");
                if (messageWords.Length > 0) return PlanDraft(destination, messageWords);
                waiting = destination;
                return new VoiceReply("Go ahead.");
            }
            var draft = Draft.Match(text);
            if (waiting != null && !draft.Success)
            {
                var destination = waiting;
                var composer = prepared;
                CancelPending();
                if (NewAction.IsMatch(text)) return null;
                var messageText = VoiceDraftFormatting.Format(text);
                return composer == null ? PlanDraft(destination, messageText) : BoundDraft(composer, messageText);
            }
            if (!draft.Success) return null;
            var explicitTarget = Destination(draft);
            var selected = explicitTarget.Length > 0 ? explicitTarget : (waiting ?? target ?? "focused");
            var words = VoiceDraftFormatting.Format(draft.Groups["text"].Value);
            if (words.Length > 0 && !Regex.IsMatch(words, @"\A(?:a (?:prompt|message|reply|note)|this)[.!?]?\z",
                RegexOptions.IgnoreCase))
            {
                var composer = prepared;
                CancelPending();
                return explicitTarget.Length == 0 && composer != null ? BoundDraft(composer, words) : PlanDraft(selected, words);
            }
            waiting = selected;
            return new VoiceReply("Go ahead.");
        }

        private VoiceReply OpenAndDraft(string destination, string text)
        {
            var label = ChatName(destination);
            var app = LocalDesktopApp.Find(label);
            if (app == null) return new VoiceReply("I couldn't find " + label + " on this laptop.");
            return new VoiceReply("Opening " + label + ".", stopping =>
            {
                stopping.ThrowIfCancellationRequested();
                if (!app.Launch()) return "Windows couldn't open " + label + ".";
                target = destination;
                if (text.Length == 0)
                {
                    waiting = destination;
                    return "Go ahead.";
                }
                if (Regex.IsMatch(text, @"\Ato\s+", RegexOptions.IgnoreCase))
                    return "Open that person's chat first, then tell me the message.";
                var clock = Stopwatch.StartNew();
                do
                {
                    stopping.ThrowIfCancellationRequested();
                    var composer = FocusedTextTarget.Capture(destination, focusComposer: true);
                    if (composer != null) return composer.Insert(text) ? null : "I couldn't verify the draft. Please check it before trying again.";
                } while (clock.ElapsedMilliseconds < 2400 && !stopping.WaitHandle.WaitOne(120));
                stopping.ThrowIfCancellationRequested();
                return "Open the " + label + " chat where you want the draft.";
            });
        }

        private VoiceReply PlanAddressedDiscord(DiscordDraftRequest request)
        {
            CancelPending();
            return new VoiceReply("Looking for that Discord chat.", stopping =>
            {
                stopping.ThrowIfCancellationRequested();
                var composer = BoundDesktopDrafts.Discord(request.Recipient, stopping);
                if (composer == null) return "I couldn't verify that Discord chat. Open the direct message and try again.";
                target = "discord";
                if (request.Body.Length > 0) return Describe(composer.Write(request.Body, stopping));
                waiting = "discord";
                prepared = composer;
                return "What should the message say?";
            });
        }

        private VoiceReply PlanClaude(string draft = null, bool dictateNext = false)
        {
            CancelPending();
            return new VoiceReply(string.IsNullOrEmpty(draft) ? "Opening Claude." : "Preparing your Claude draft.", stopping =>
            {
                stopping.ThrowIfCancellationRequested();
                var composer = BoundDesktopDrafts.Claude(stopping);
                if (composer == null) return "I couldn't verify an editable Claude conversation. Open one and try again.";
                UseClaude();
                if (!string.IsNullOrEmpty(draft)) return Describe(composer.Write(draft, stopping));
                if (dictateNext)
                {
                    waiting = "claude";
                    prepared = composer;
                    return "What should the prompt say?";
                }
                return "Claude is ready.";
            });
        }

        private static VoiceReply PlanDraft(string destination, string text)
        {
            if (text.Length == 0) return new VoiceReply("Tell me what you'd like to write.");
            if (destination == "claude")
                return new VoiceReply("Drafting in Claude.", stopping =>
                {
                    stopping.ThrowIfCancellationRequested();
                    var composer = BoundDesktopDrafts.Claude(stopping);
                    return composer == null ? "Open an editable Claude conversation and try again." : Describe(composer.Write(text, stopping));
                });

            var chat = destination == "focused" ? null : destination;
            var window = FocusedTextTarget.Capture(chat, focusComposer: true);
            if (window == null)
                return new VoiceReply(chat != null ? "Open the " + ChatName(chat) + " chat you want to draft in."
                    : "Put the cursor where you'd like the draft.");
            return new VoiceReply("I'll put that in the draft.", stopping =>
            {
                stopping.ThrowIfCancellationRequested();
                return window.Insert(text) ? null : "The writing field changed. Say the draft again when it's ready.";
            });
        }

        private static VoiceReply BoundDraft(VerifiedComposer composer, string text)
        {
            return new VoiceReply("Preparing the draft.", stopping =>
            {
                stopping.ThrowIfCancellationRequested();
                return Describe(composer.Write(text, stopping));
            });
        }

        private static string Describe(DraftWrite result)
        {
            switch (result)
            {
                case DraftWrite.Saved: return "Your draft is ready to review.";
                case DraftWrite.ExistingDraft: return "There's already a draft in that field. Review it first.";
                case DraftWrite.ChangedTarget: return "The conversation changed. Open the intended conversation and try again.";
                default: return "I couldn't verify the draft. Please check the field before trying again.";
            }
        }

        private static string Destination(Match match) { return match.Groups["target"].Value.Replace(" ", "").ToLowerInvariant(); }
        private static string ChatName(string destination) { return destination == "discord" ? "Discord" : "WhatsApp"; }

        private static Regex Pattern(string pattern)
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }
}
