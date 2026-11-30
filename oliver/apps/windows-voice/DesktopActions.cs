using System;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    internal sealed class DesktopDraft
    {
        private static readonly Regex Ask = new Regex(
            @"\A(?:please\s+)?(?<open>open Claude,?\s+and\s+)?(?:ask Claude(?: to)?|ask it(?: to)?|send Claude(?: the prompt)?)\s+(?<prompt>.+)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex OpenClaude = new Regex(
            @"\A(?:please\s+)?open Claude[.!]?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex OpenApp = new Regex(
            @"\A(?:(?:hey|okay|ok|alright|so)[ ,]+)?(?:oliver[ ,]+)?(?:(?:can|could|would|will) you |i(?:['’]d| would) like to |i (?:want|need) to |let['’]s )?(?:please )?(?:just )?(?:open(?: up)?|launch|start|pull up|bring up|switch(?: over| back)? to|go(?: back| over)? to|move(?: over)? to|jump to|focus|show me|take me to)(?: the| my)? (?<app>[\p{L}\p{N}][\p{L}\p{N} .&'’()+#-]{0,79}?)(?: app| window)?(?: on my (?:laptop|computer))?(?:,? (?:real quick|right now|for me|please|instead))*[.!?]?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public readonly string Action;
        public readonly string Text;
        public readonly LocalDesktopApp App;

        private DesktopDraft(string action, string text, LocalDesktopApp app = null)
        {
            Action = action;
            Text = text;
            App = app;
        }

        public static DesktopDraft Parse(string text, bool localApps = false)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (!localApps && VoiceTasks.IsNotepad(text)) return new DesktopDraft("notepad", "Open Notepad");
            if (OpenClaude.IsMatch(text)) return new DesktopDraft("claude_site", "Open Claude");
            var ask = Ask.Match(text);
            if (ask.Success && ValidPrompt(ask.Groups["prompt"].Value))
                return new DesktopDraft(ask.Groups["open"].Success ? "claude_site_and_prompt" : "claude",
                    ask.Groups["prompt"].Value);
            if (!localApps || ask.Success) return null;
            var open = OpenApp.Match(Regex.Replace(text, @"\s+", " ").Trim());
            if (!open.Success) return null;
            var candidate = open.Groups["app"].Value.Trim();
            if (Regex.IsMatch(candidate, @"\A(?:an?\s+)?(?:example|explanation|summary|idea|way|how|what|why|when|where|something|anything|that|this|it)\b", RegexOptions.IgnoreCase))
                return null;
            var app = LocalDesktopApp.Find(candidate);
            return app == null ? null : new DesktopDraft("open_app", "Open " + app.Name, app);
        }

        public static bool ValidPrompt(string text)
        {
            return !string.IsNullOrWhiteSpace(text) && text.Length <= 3000 &&
                !text.Any(c => c < ' ' && c != '\t' && c != '\r' && c != '\n');
        }

        public bool TakesPrompt { get { return Action == "claude" || Action == "claude_site_and_prompt"; } }
    }

    internal sealed class DesktopActions : IDisposable
    {
        private const string ClaudeSite = "https://claude.ai/new";
        private readonly VoiceTaskClient client;
        private readonly Guid? requestedExecutor;
        private readonly Action openClaude;

        public DesktopActions(string origin, string token, string executor, Action openClaude = null)
        {
            this.openClaude = openClaude ?? OpenSite;
            if (!string.IsNullOrWhiteSpace(executor))
            {
                Guid id;
                if (!Guid.TryParseExact(executor, "D", out id))
                    throw new ArgumentException("Enter a Windows executor ID in UUID format.");
                requestedExecutor = id;
            }
            if (!string.IsNullOrEmpty(token)) client = new VoiceTaskClient(origin, token);
        }

        public string Execute(DesktopDraft draft, string text, Guid requestId, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            if (draft.Action == "claude_site")
            {
                openClaude();
                return "Opened Claude in your browser.";
            }
            if (draft.App != null)
            {
                try
                {
                    return draft.App.Launch() ? "Asked Windows to open " + draft.App.Name + "."
                        : draft.App.Name + " is no longer in the Windows app list.";
                }
                catch (InvalidOperationException) { return "Windows could not open " + draft.App.Name + "."; }
            }
            if (client == null)
                return "Connect Daisy to your Oliver host to send this request.";
            try
            {
                if (draft.TakesPrompt)
                {
                    if (!DesktopDraft.ValidPrompt(text)) return "Enter a prompt of up to 3,000 characters.";
                    var run = Submit(() => client.SubmitClaude(requestId, text.Trim(), stopping));
                    var siteFailed = false;
                    if (draft.Action == "claude_site_and_prompt")
                    {
                        try { openClaude(); }
                        catch (System.ComponentModel.Win32Exception) { siteFailed = true; }
                    }
                    var result = Track(run, client.ClaudeStatus, ClaudeResult,
                        "Claude is still working. Check recent runs in Oliver.", 50, stopping);
                    return siteFailed ? "Your prompt was accepted. The browser could not open.\n\n" + result : result;
                }
                if (draft.Action != "notepad") return "This command is unavailable.";
                var executors = client.Executors(stopping);
                Guid executor;
                if (requestedExecutor.HasValue && executors.Contains(requestedExecutor.Value))
                    executor = requestedExecutor.Value;
                else if (!requestedExecutor.HasValue && executors.Length == 1)
                    executor = executors[0];
                else
                    return "Pair a Windows worker or select the executor in Oliver desktop setup.";
                var task = Submit(() => client.Submit(requestId, executor, stopping));
                return Track(task, client.Status, VoiceTasks.ResultText,
                    "Waiting for Windows. Check recent tasks in Oliver.", 8, stopping);
            }
            catch (VoiceHostException error)
            {
                return error.Unconfirmed
                    ? "Oliver could not confirm the request. Check recent activity before sending it again."
                    : error.Message;
            }
        }

        private static VoiceTask Submit(Func<VoiceTask> send)
        {
            try { return send(); }
            catch (VoiceHostException error)
            {
                if (!error.Unconfirmed) throw;
                return send();
            }
        }

        private static string Track(VoiceTask task, Func<Guid, CancellationToken, VoiceTask> status,
            Func<VoiceTask, string> describe, string pending, int seconds, CancellationToken stopping)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
                try
                {
                    string result;
                    while ((result = describe(task)) == null)
                    {
                        if (timeout.Token.WaitHandle.WaitOne(750)) timeout.Token.ThrowIfCancellationRequested();
                        task = status(task.Id, timeout.Token);
                    }
                    return result;
                }
                catch (OperationCanceledException) { stopping.ThrowIfCancellationRequested(); }
                catch (VoiceHostException) { return pending; }
            }
            return pending;
        }

        private static string ClaudeResult(VoiceTask run)
        {
            switch (run.State)
            {
                case "running": return null;
                case "completed": return string.IsNullOrWhiteSpace(run.Result) ? "Claude finished." : run.Result;
                case "needs_input": return "Claude needs more input.\n\n" + (run.Result ?? "Open the run in Oliver.");
                case "incomplete": return "Claude returned an incomplete answer. Check the run in Oliver.";
                case "failed": return "Claude could not complete this request.";
                default: return "Oliver could not verify Claude’s outcome. Check recent runs.";
            }
        }

        private static void OpenSite()
        {
            using (Process.Start(new ProcessStartInfo(ClaudeSite) { UseShellExecute = true })) { }
        }

        public void Dispose() { if (client != null) client.Dispose(); }
    }
}
