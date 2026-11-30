using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    internal sealed class AppSwitchVoice
    {
        private const string LeadIn = @"\A(?:(?:hey|hi|hello|okay|ok|alright|so|uh|um)[ ,.:!?–—-]+)*(?:oliver[ ,.:!?–—-]+)?(?:(?:can|could|would|will) you |i(?:['’]d| would) like to |i (?:want|need) to |let['’]s )?(?:please )?(?:just )?";
        private const string Tail = @"(?:,? (?:real quick|right now|now|for me|please|instead))*\s*[.!?]*\z";
        private static readonly Regex NextApp = Pattern(LeadIn +
            @"(?:(?:switch(?: over)?|change|go(?: over)?|move(?: over)?|jump|flip|cycle|tab)(?: to)? (?:the )?(?:next|other) (?:app|application|window)|" +
            @"(?:next|other) (?:app|application|window)|" +
            @"(?:switch|change|cycle|flip) (?:the )?(?:apps?|applications?|windows?)|alt[\s-]*tab)" + Tail);
        private static readonly Regex PrevApp = Pattern(LeadIn +
            @"(?:(?:switch(?: back)?|go(?: back)?|move(?: back)?|return|jump(?: back)?|flip(?: back)?)(?: to)? (?:the )?(?:previous|prev|last) (?:app|application|window)|" +
            @"(?:previous|prev|last) (?:app|application|window)|" +
            @"go back|switch back(?: to (?:the )?(?:last|previous|other) (?:app|application|window))?)" + Tail);
        private static readonly Regex FromToApp = Pattern(LeadIn +
            @"(?:(?:switch|go|move|jump|change|flip|head)(?: over)? )?from (?:the )?[\p{L}\p{N} .&'’()+#-]{1,40}? (?:to|into) (?:the |my )?" +
            @"(?<target>[\p{L}\p{N}][\p{L}\p{N} .&'’()+#-]{0,60}?)(?: app| window)?" + Tail);
        private static readonly Regex NamedPair = Pattern(LeadIn +
            @"(?:brave|spotify|notion|chrome|edge|vs code|discord|steam) to (?<target>brave|spotify|notion|chrome|edge|vs code|discord|steam)" + Tail);
        private static readonly Regex DirectSwitch = Pattern(LeadIn +
            @"(?:switch(?: over| back)? to|go(?: back| over)? to|move(?: over)? to|jump(?: over)? to|head(?: over)? to|flip(?: over)? to|change to|focus(?: on)?|bring up|pull up|take me to|show me)" +
            @" (?:the |my )?(?<target>[\p{L}\p{N}][\p{L}\p{N} .&'’()+#-]{0,60}?)(?: app| window)?" + Tail);
        private static readonly Regex TabWord = Pattern(@"\btabs?\b");
        private static readonly Regex ChainOrClause = Pattern(@"\b(?:and then|then|and (?:play|search|find|write|draft|type|open|edit|update|check)|in (?:brave|chrome|edge|browser)|on (?:brave|chrome|edge|browser|youtube|spotify|netflix|steam))\b");
        private static readonly Regex ExcludeTarget = Pattern(@"\A(?:next|previous|prev|last|other|first|second|third|fourth|fifth|the |my |this |that |an? |it\z|there\z|here\z|example\b|how\b|what\b|why\b|when\b|where\b|youtube\b|netflix\b|github\b|instagram\b|liked songs\b|spotify library\b|my library\b|the browser\b|browser\b)");

        private readonly Func<List<DesktopWindows.AppWindow>> listWindows;
        private readonly Func<IntPtr> foregroundHandle;
        private readonly Func<IntPtr, CancellationToken, bool> activate;
        private readonly Func<string, LocalDesktopApp> findApp;
        private List<IntPtr> cycleOrder;
        private IntPtr lastSwitchedHandle;
        private IntPtr previousHandle;

        public AppSwitchVoice()
            : this(DesktopWindows.SwitchableWindows, DesktopWindows.ForegroundHandle, DesktopWindows.TryActivate, LocalDesktopApp.Find) { }

        internal AppSwitchVoice(Func<List<DesktopWindows.AppWindow>> listWindows, Func<IntPtr> foregroundHandle,
            Func<IntPtr, CancellationToken, bool> activate, Func<string, LocalDesktopApp> findApp)
        {
            this.listWindows = listWindows ?? DesktopWindows.SwitchableWindows;
            this.foregroundHandle = foregroundHandle ?? DesktopWindows.ForegroundHandle;
            this.activate = activate ?? DesktopWindows.TryActivate;
            this.findApp = findApp ?? LocalDesktopApp.Find;
        }

        public void Reset()
        {
            cycleOrder = null;
            lastSwitchedHandle = IntPtr.Zero;
            previousHandle = IntPtr.Zero;
        }

        internal static bool IsRelativeNext(string text)
        {
            var clean = Clean(text);
            return clean.Length > 0 && !TabWord.IsMatch(clean) && NextApp.IsMatch(clean);
        }

        internal static bool IsRelativePrevious(string text)
        {
            var clean = Clean(text);
            return clean.Length > 0 && !TabWord.IsMatch(clean) && PrevApp.IsMatch(clean);
        }

        internal static string ResolveTargetApp(string text)
        {
            var clean = Clean(text);
            if (clean.Length == 0 || clean.Length > 140 || TabWord.IsMatch(clean) || ChainOrClause.IsMatch(clean))
                return null;
            var match = FromToApp.Match(clean);
            if (!match.Success) match = NamedPair.Match(clean);
            if (!match.Success) match = DirectSwitch.Match(clean);
            if (!match.Success) return null;
            var target = match.Groups["target"].Value.Trim();
            if (target.Length == 0 || ExcludeTarget.IsMatch(target)) return null;
            return target;
        }

        public VoiceReply Plan(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 160) return null;
            if (IsRelativeNext(text))
                return new VoiceReply(null, stopping => CycleRelative(+1, stopping));
            if (IsRelativePrevious(text))
                return new VoiceReply(null, stopping => CycleRelative(-1, stopping));

            var target = ResolveTargetApp(text);
            if (target == null) return null;

            var windows = SafeWindows();
            var matched = FindMatchingWindow(windows, target, foregroundHandle());
            if (matched != null)
            {
                return new VoiceReply(null, stopping =>
                {
                    stopping.ThrowIfCancellationRequested();
                    var current = foregroundHandle();
                    if (current == matched.Handle)
                        return matched.DisplayName + " is already in front.";
                    if (current != IntPtr.Zero) previousHandle = current;
                    cycleOrder = null;
                    lastSwitchedHandle = matched.Handle;
                    return activate(matched.Handle, stopping)
                        ? "Switched to " + matched.DisplayName + "."
                        : matched.DisplayName + " is open, though Windows kept the current window in front.";
                }, "Switched to " + matched.DisplayName + ".");
            }

            if (FromToApp.IsMatch(Clean(text)))
            {
                var app = findApp(target);
                if (app != null)
                {
                    return new VoiceReply("Switching to " + app.Name + ".", stopping =>
                    {
                        stopping.ThrowIfCancellationRequested();
                        switch (app.LaunchDetailed(stopping))
                        {
                            case AppLaunchResult.Foregrounded: return null;
                            case AppLaunchResult.OpenedInBackground:
                                return app.Name + " is open, though Windows kept the current window in front.";
                            default: return "Windows couldn't open " + app.Name + ".";
                        }
                    }, app.Name + " opened.");
                }
            }
            return null;
        }

        private string CycleRelative(int step, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            var windows = SafeWindows();
            if (windows.Count == 0) return "There aren't any open app windows to switch to.";
            if (windows.Count == 1) return "Only " + windows[0].DisplayName + " is open right now.";

            var current = foregroundHandle();
            if (step < 0 && previousHandle != IntPtr.Zero && previousHandle != current)
            {
                var prevWindow = windows.FirstOrDefault(w => w.Handle == previousHandle);
                if (prevWindow != null)
                    return ActivateTarget(prevWindow, current, stopping);
            }

            var byHandle = new Dictionary<IntPtr, DesktopWindows.AppWindow>();
            foreach (var w in windows) byHandle[w.Handle] = w;

            if (cycleOrder == null || current != lastSwitchedHandle ||
                cycleOrder.Count(h => byHandle.ContainsKey(h)) < 2)
            {
                cycleOrder = new List<IntPtr>();
                if (current != IntPtr.Zero && byHandle.ContainsKey(current)) cycleOrder.Add(current);
                foreach (var w in windows)
                    if (!cycleOrder.Contains(w.Handle)) cycleOrder.Add(w.Handle);
            }
            else
            {
                cycleOrder.RemoveAll(h => !byHandle.ContainsKey(h));
                foreach (var w in windows)
                    if (!cycleOrder.Contains(w.Handle)) cycleOrder.Add(w.Handle);
            }

            int idx = cycleOrder.IndexOf(current);
            if (idx < 0) idx = 0;
            int nextIndex = (idx + step + cycleOrder.Count) % cycleOrder.Count;
            var target = byHandle[cycleOrder[nextIndex]];
            return ActivateTarget(target, current, stopping);
        }

        private string ActivateTarget(DesktopWindows.AppWindow target, IntPtr current, CancellationToken stopping)
        {
            if (current != IntPtr.Zero && current != target.Handle) previousHandle = current;
            lastSwitchedHandle = target.Handle;
            return activate(target.Handle, stopping)
                ? "Switched to " + target.DisplayName + "."
                : "Tried switching to " + target.DisplayName + ", though Windows kept the current window in front.";
        }

        internal static DesktopWindows.AppWindow FindMatchingWindow(IList<DesktopWindows.AppWindow> windows,
            string spokenTarget, IntPtr foreground)
        {
            var key = NormalizeKey(CanonicalAlias(spokenTarget));
            if (key.Length == 0 || windows == null || windows.Count == 0) return null;

            var exact = windows.Where(w =>
                NormalizeKey(w.DisplayName) == key || NormalizeKey(w.ProcessName) == key).ToList();
            if (exact.Count > 0)
                return exact.FirstOrDefault(w => w.Handle != foreground) ?? exact[0];

            var partial = windows.Where(w =>
                NormalizeKey(w.DisplayName).Contains(key) ||
                NormalizeKey(w.ProcessName).Contains(key)).ToList();
            if (partial.Count == 0) return null;
            return partial.FirstOrDefault(w => w.Handle != foreground) ?? partial[0];
        }

        internal static string CanonicalAlias(string name)
        {
            switch ((name ?? "").Trim().ToLowerInvariant())
            {
                case "vs code": case "vscode": case "code": case "visual studio code": return "Visual Studio Code";
                case "brave browser": case "brave": return "Brave";
                case "chrome": case "google chrome": return "Google Chrome";
                case "edge": case "microsoft edge": return "Microsoft Edge";
                case "note pad": case "notepad": return "Notepad";
                case "calc": case "calculator": return "Calculator";
                case "file manager": case "explorer": case "files": case "file explorer": return "File Explorer";
                case "terminal": case "windows terminal": case "powershell": return "Windows Terminal";
                case "whats app": case "what's app": case "whatsapp": return "WhatsApp";
                case "teams": case "microsoft teams": return "Microsoft Teams";
                default: return (name ?? "").Trim();
            }
        }

        private List<DesktopWindows.AppWindow> SafeWindows()
        {
            try { return listWindows() ?? new List<DesktopWindows.AppWindow>(); }
            catch (InvalidOperationException) { return new List<DesktopWindows.AppWindow>(); }
            catch (System.ComponentModel.Win32Exception) { return new List<DesktopWindows.AppWindow>(); }
        }

        private static string Clean(string text)
        {
            return Regex.Replace(text ?? "", @"\s+", " ").Trim();
        }

        private static string NormalizeKey(string text)
        {
            return Regex.Replace((text ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]", "");
        }

        private static string NormalizeWords(string text)
        {
            return Regex.Replace((text ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
        }

        private static Regex Pattern(string expression)
        {
            return new Regex(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }
}
