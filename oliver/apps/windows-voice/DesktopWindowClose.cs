using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    internal static class DesktopWindowClose
    {
        private static readonly Regex Request = new Regex(
            @"\A(?:oliver[ ,]+)?(?:(?:can|could|would) you )?(?:please )?(?:close|quit|exit)(?: the)? " +
            @"(?<target>[\p{L}\p{N}][\p{L}\p{N} .&'’()+#-]{0,79}?)(?: app| window)?" +
            @"(?:,? for me)?(?:,? (?:please|instead))?[.!?]*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Broad = new Regex(@"\A(?:all(?:\s|$)|every(?:\s|$)|everything\b|windows\z|computer\b|laptop\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly IDictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "brave browser", "Brave" }, { "google chrome", "Chrome" },
            { "microsoft edge", "Edge" }, { "note pad", "Notepad" }, { "calc", "Calculator" },
            { "vs code", "Visual Studio Code" }, { "vscode", "Visual Studio Code" }, { "code", "Visual Studio Code" },
            { "file manager", "File Explorer" }, { "explorer", "File Explorer" },
            { "whats app", "WhatsApp" }, { "what's app", "WhatsApp" },
        };
        private static readonly IDictionary<string, string[]> Processes = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "Browser", new[] { "brave", "chrome", "msedge", "firefox", "opera", "vivaldi" } },
            { "Calculator", new[] { "CalculatorApp", "Calculator", "win32calc" } },
            { "Claude", new[] { "Claude" } },
            { "Edge", new[] { "msedge" } },
            { "File Explorer", new[] { "explorer" } },
            { "Visual Studio Code", new[] { "Code" } },
            { "WhatsApp", new[] { "WhatsApp", "WhatsApp.Root" } },
            { "Windows Terminal", new[] { "WindowsTerminal" } },
        };

        internal static string Target(string text)
        {
            var match = Request.Match(Regex.Replace(text ?? "", @"\s+", " ").Trim());
            if (!match.Success) return null;
            var target = match.Groups["target"].Value.Trim();
            if (Regex.IsMatch(target, @"\A(?:this|current|active)(?: (?:app|window))?\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return "this window";
            string canonical;
            if (Names.TryGetValue(target, out canonical)) return canonical;
            if (target.Length > 0 && char.IsLower(target[0]))
                return char.ToUpperInvariant(target[0]) + target.Substring(1);
            return target;
        }

        public static VoiceReply Plan(string text)
        {
            var target = Target(text);
            if (target == null) return null;
            if (Broad.IsMatch(target)) return new VoiceReply("Tell me which app to close.");

            var foreground = DesktopWindows.ActiveWindow();
            bool current = target == "this window";
            IList<DesktopWindows.WindowToClose> windows;
            if (current)
                windows = foreground == null ? new DesktopWindows.WindowToClose[0] : new[] { foreground };
            else
                windows = DesktopWindows.WindowsForClose(Matches(target));

            if (windows.Count == 0)
                return new VoiceReply(current ? "I couldn't identify a window to close." : "I couldn't find an open " + target + " window.");
            var chosen = ChooseWindow(windows, foreground == null ? IntPtr.Zero : foreground.Handle);
            if (chosen == null)
                return new VoiceReply("There are several " + target + " windows. Switch to the one you want to close.");

            var name = current ? "the current window" : target == "Browser" ? "the browser window" : target;
            return new VoiceReply("Closing " + name + ".", stopping =>
            {
                switch (DesktopWindows.RequestClose(chosen, stopping))
                {
                    case DesktopWindows.CloseResult.Closed: return null;
                    case DesktopWindows.CloseResult.Pending: return "That window is still open. Check whether the app needs you to save something.";
                    default: return "Windows didn't accept the close request.";
                }
            });
        }

        internal static DesktopWindows.WindowToClose ChooseWindow(IList<DesktopWindows.WindowToClose> windows, IntPtr foreground)
        {
            return windows.Count == 1 ? windows[0] : windows.FirstOrDefault(window => window.Handle == foreground);
        }

        internal static Func<string, bool> Matches(string name)
        {
            string[] processes;
            if (Processes.TryGetValue(name, out processes))
                return process => processes.Contains(process, StringComparer.OrdinalIgnoreCase);
            var expected = ProcessKey(name);
            return process => expected.Length > 0 && expected == ProcessKey(process);
        }

        private static string ProcessKey(string name)
        {
            return Regex.Replace(name.ToLowerInvariant(), @"[^\p{L}\p{N}]", "");
        }
    }
}

