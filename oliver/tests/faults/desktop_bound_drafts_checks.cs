using System;
using System.IO;
using System.Threading;

namespace Oliver.Voice
{
    public static class DesktopBoundDraftsChecks
    {
        public static void Run()
        {
            AssertRequest("Oliver, open Discord and text FixtureFalcon, a friend of mine.", "FixtureFalcon", "");
            AssertRequest("Can you message @friend.name on Discord saying I'll check tonight?", "friend.name", "I'll check tonight?");
            AssertRequest("Write a Discord reply to Alex Rivers: hello comma new line see you soon period", "Alex Rivers", "hello,\nsee you soon.");
            foreach (var phrase in new[] { "Explain how to message Alex on Discord", "Don't text Alex on Discord",
                "Open Discord and text @everyone saying hello", "Open Discord and text #general saying hello" })
                Require(DiscordDraftRequest.Parse(phrase) == null, "A non-addressed or unsafe request reached a draft.");

            Require(DiscordDraftRequest.MatchesComposer("Message @FixtureFalcon", "fixturefalcon"), "The intended DM was rejected.");
            foreach (var label in new[] { "Message #FixtureFalcon", "Message @NotFixtureFalcon", "Message @FixtureFalcon-old", "Message", "FixtureFalcon" })
                Require(!DiscordDraftRequest.MatchesComposer(label, "FixtureFalcon"), "An unrelated composer matched the recipient.");
            Require(DiscordDraftRequest.MatchesSuggestion("FixtureFalcon, Direct Message", "FixtureFalcon") &&
                !DiscordDraftRequest.MatchesSuggestion("FixtureFalcon-old", "FixtureFalcon") &&
                !DiscordDraftRequest.MatchesSuggestion("#FixtureFalcon", "FixtureFalcon"), "Discord search accepted an unrelated result.");

            Require(ComposerSafety.IsClaudePage("https://claude.ai/new"), "Claude's new conversation was rejected.");
            Require(ComposerSafety.IsClaudePage("https://claude.ai/chat/6ad0d0c6-2fa5-4913-b48c-d2125d92d019"), "A Claude conversation was rejected.");
            foreach (var uri in new[] { "http://claude.ai/new", "https://claude.ai.example.test/new", "https://claude.ai:81/new",
                "https://claude.ai@example.test/new", "https://claude.ai/login", "https://claude.ai/new?prompt=secret",
                "https://user@claude.ai/new", "https://claude.ai/new#unverified" })
                Require(!ComposerSafety.IsClaudePage(uri), "An untrusted or unexpected Claude route was accepted.");

            var dictation = new VoiceDictation();
            var draft = dictation.Plan("Open Discord and text FixtureFalcon saying hello friend.");
            Require(draft != null && draft.AfterSpeech != null && draft.Speech.Contains("Discord"), "Named Discord drafting did not reach the installed voice planner.");
            var claude = dictation.Plan("Open Claude and write a prompt: compare these examples.");
            Require(claude != null && claude.AfterSpeech != null && claude.Speech.Contains("Claude"), "Claude drafting did not reach the installed voice planner.");
            using (var token = new CancellationTokenSource())
            {
                token.Cancel();
                try { draft.AfterSpeech(token.Token); throw new InvalidOperationException("A cancelled Discord action ran."); }
                catch (OperationCanceledException) { }
                try { claude.AfterSpeech(token.Token); throw new InvalidOperationException("A cancelled Claude action ran."); }
                catch (OperationCanceledException) { }
            }
        }

        public static void RunDiscordWindow(string directory)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6)))
            {
                Require(VerifiedComposer.Capture("discord", "FixtureFalcon") == null, "The loose composer was accepted.");
                Require(DiscordQuickSwitch.TryOpen("FixtureFalcon", timeout.Token), "The quick switcher did not select its exact result.");
                var composer = BoundDesktopDrafts.Wait(() => VerifiedComposer.Capture("discord", "FixtureFalcon"), 1800, timeout.Token);
                Require(composer != null, "The named Discord composer was not found through Windows UI Automation.");
                const string draft = "Friendly fixture message.\nSecond line.";
                Require(composer.Write(draft, timeout.Token) == DraftWrite.Saved, "The exact Discord draft did not pass the readback check.");
                Require(File.Exists(Path.Combine(directory, "receipt.txt")) &&
                    ComposerSafety.MatchesDraft(File.ReadAllText(Path.Combine(directory, "receipt.txt")), draft),
                    "The intended composer did not receive the draft.");
                Require(composer.Write("replacement", timeout.Token) == DraftWrite.ExistingDraft, "An existing draft could be replaced.");
                File.WriteAllText(Path.Combine(directory, "move.txt"), "move");
                Require(BoundDesktopDrafts.Wait(() => File.Exists(Path.Combine(directory, "moved.txt")) ? "ready" : null,
                    1500, timeout.Token) != null, "The fixture did not move to another conversation.");
                Require(composer.Write("wrong chat", timeout.Token) == DraftWrite.ChangedTarget, "A stale Discord composer was writable.");
            }
        }

        public static void RunClaudeWindow(string directory)
        {
            var composer = VerifiedComposer.Capture("claude");
            Require(composer != null, "The Claude prompt composer was not found through Windows UI Automation.");
            const string draft = "Compare the fixture examples.";
            Require(composer.Write(draft, CancellationToken.None) == DraftWrite.Saved &&
                ComposerSafety.MatchesDraft(File.ReadAllText(Path.Combine(directory, "receipt.txt")), draft),
                "The intended Claude composer did not receive the draft.");
        }

        private static void AssertRequest(string phrase, string recipient, string body)
        {
            var request = DiscordDraftRequest.Parse(phrase);
            Require(request != null && request.Recipient == recipient && request.Body == body, "The named draft lost its target or dictated body.");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
