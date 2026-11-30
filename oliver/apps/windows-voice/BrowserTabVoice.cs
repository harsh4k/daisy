using System;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    internal static class BrowserTabVoice
    {
        private const string Polite = @"\A(?:(?:hey|hi|hello|okay|ok|alright|so|uh|um)[ ,.:!?–—-]+)*(?:oliver[ ,.:!?–—-]+)?(?:(?:could|can|would|will) you |i(?:['’]d| would) like to |i want to |let['’]s )?(?:please )?(?:just )?";
        private const string Browsers = @"(?<browser>brave(?: browser)?|google chrome|chrome|microsoft edge|edge|(?:web )?browser)";
        private const string Tail = @"(?:,? (?:real quick|right now|now|for me|please|instead))*\s*[.!?]*\z";
        private const string Where = @"(?: (?:in|on) (?:(?:my|the) )?" + Browsers + ")?";
        private const string MoveVerb = @"(?:switch(?: over| back)?(?: to)?|change(?: to)?|go(?: back| over)?(?: to)?|move(?: over| back)?(?: to)?|jump(?: over)?(?: to)?|flip(?: over)?(?: to)?|head(?: to)?|show(?: me)?|bring up|pull up|open|focus|take me to)";
        private static readonly Regex BareSwitch = Pattern(Polite + @"(?:switch|change|flip|cycle) (?:the )?tabs?" + Where + Tail);
        private static readonly Regex Relative = Pattern(Polite + @"(?:" + MoveVerb + @" )?(?:(?:the|my) )?" +
            @"(?<direction>next|previous|prev|last|right|left|prior) (?:browser )?tabs?" + Where + Tail);
        private static readonly Regex Step = Pattern(Polite + @"(?:go|move|switch|tab) (?<direction>back|forward|left|right)(?: (?:one|a) tab)?" + Where + Tail);
        private static readonly Regex Indexed = Pattern(Polite + @"(?:" + MoveVerb + @" )?(?:(?:the|my) )?(?:(?<ordinal>first|second|third|fourth|fifth) tab|tab (?:number )?" +
            @"(?<number>\d{1,2}|one|two|three|four|five|six|seven|eight|nine|ten|last))" + Where + Tail);
        private static readonly Regex Titled = Pattern(Polite + MoveVerb + @" (?:(?:the|my) )?" +
            @"(?<title>[\p{L}\p{N}][\p{L}\p{N} .&'’_-]{0,75}?) tab" + Where + Tail);
        private static readonly Regex Open = Pattern(Polite + @"(?:open|launch|start|bring up|pull up|switch to|go to|move to|show me|focus) (?:(?:the|my) )?" + Browsers +
            @"(?: on my (?:laptop|computer))?" + Tail);
        private static readonly string[] Numbers = { "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten" };
        private static readonly string[] Ordinals = { "first", "second", "third", "fourth", "fifth" };

        internal sealed class Request
        {
            public string Browser, Title;
            public int Relative, Number;
        }

        private static Regex Pattern(string expression)
        {
            return new Regex(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static string Browser(string label)
        {
            switch ((label ?? "").Trim().ToLowerInvariant())
            {
                case "brave": case "brave browser": return "brave";
                case "chrome": case "google chrome": return "chrome";
                case "edge": case "microsoft edge": return "msedge";
                default: return null;
            }
        }

        private static string ChooseBrowser(string explicitBrowser)
        {
            return explicitBrowser ?? VoiceMediaDesktop.ChooseBrowser(false, DesktopWindows.ForegroundProcess(), VoiceMediaDesktop.BrowserHasWindow);
        }

        internal static Request Resolve(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 150) return null;
            text = Regex.Replace(text, @"\s+", " ").Trim();
            var bare = BareSwitch.Match(text);
            if (bare.Success)
                return new Request { Browser = Browser(bare.Groups["browser"].Value), Relative = 1 };
            var directionMatch = Relative.Match(text);
            if (!directionMatch.Success) directionMatch = Step.Match(text);
            if (directionMatch.Success)
            {
                var direction = directionMatch.Groups["direction"].Value.ToLowerInvariant();
                if (direction == "back" || direction == "forward" || direction == "left" || direction == "right")
                {
                    if (!Regex.IsMatch(text, @"\btabs?\b", RegexOptions.IgnoreCase)) return null;
                }
                bool isNext = direction == "next" || direction == "forward" || direction == "right";
                return new Request
                {
                    Browser = Browser(directionMatch.Groups["browser"].Value),
                    Relative = direction == "last" ? 0 : isNext ? 1 : -1,
                    Number = direction == "last" ? -1 : 0,
                };
            }
            var indexed = Indexed.Match(text);
            if (indexed.Success)
            {
                int index = 0;
                if (indexed.Groups["ordinal"].Success)
                {
                    index = Array.IndexOf(Ordinals, indexed.Groups["ordinal"].Value.ToLowerInvariant()) + 1;
                }
                else
                {
                    var spokenNumber = indexed.Groups["number"].Value.ToLowerInvariant();
                    if (!int.TryParse(spokenNumber, out index))
                        index = spokenNumber == "last" ? -1 : Array.IndexOf(Numbers, spokenNumber) + 1;
                }
                if (index == 0) return null;
                return new Request { Browser = Browser(indexed.Groups["browser"].Value), Number = index };
            }
            var titled = Titled.Match(text);
            if (!titled.Success) return null;
            var rawTitle = titled.Groups["title"].Value.Trim();
            if (Regex.IsMatch(rawTitle, @"\A(?:next|previous|last|first|second|third|fourth|fifth|browser|new)\z", RegexOptions.IgnoreCase))
                return null;
            return new Request { Browser = Browser(titled.Groups["browser"].Value), Title = rawTitle };
        }

        public static VoiceReply Plan(string text)
        {
            var tab = Resolve(text);
            if (tab != null) return new VoiceReply(null, stopping =>
            {
                stopping.ThrowIfCancellationRequested();
                var browser = ChooseBrowser(tab.Browser);
                var label = WebsiteNavigation.BrowserLabel(browser);
                string observedTitle;
                switch (BrowserSiteNavigation.SwitchTab(browser, tab, stopping, out observedTitle))
                {
                    case BrowserTabResult.Selected:
                        return string.IsNullOrWhiteSpace(observedTitle)
                            ? "Switched tabs in " + label + "."
                            : "Switched to " + observedTitle + " in " + label + ".";
                    case BrowserTabResult.SelectedBackground:
                        return (string.IsNullOrWhiteSpace(observedTitle)
                            ? "Switched tabs in " + label
                            : "Switched to " + observedTitle + " in " + label) +
                            ", though Windows kept the current window in front.";
                    case BrowserTabResult.NoWindow:
                        return "Open " + label + " first.";
                    case BrowserTabResult.MultipleWindows:
                        return "Multiple " + label + " windows are open. Say a tab title or bring the window you want to the front.";
                    case BrowserTabResult.Ambiguous:
                        return "Several tabs match that title. Say the tab number or a more specific name.";
                    case BrowserTabResult.Missing:
                        return "I couldn't find that tab in " + label + ".";
                    default:
                        return "I couldn't verify the selected tab in " + label + ".";
                }
            });
            if (string.IsNullOrWhiteSpace(text) || text.Length > 150) return null;
            var open = Open.Match(text.Trim());
            if (!open.Success) return null;
            var explicitBrowser = Browser(open.Groups["browser"].Value);
            var name = explicitBrowser == null ? "your browser" : WebsiteNavigation.BrowserLabel(explicitBrowser);
            return new VoiceReply("Opening " + name + ".", stopping => FocusOrOpenBrowser(explicitBrowser, stopping),
                (explicitBrowser == null ? "Browser" : name) + " opened.");
        }

        internal static string FocusOrOpenBrowser(string explicitBrowser, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            var browser = ChooseBrowser(explicitBrowser);
            var label = WebsiteNavigation.BrowserLabel(browser);
            var windows = DesktopWindows.FindWindows(browser);
            if (windows.Count > 1)
            {
                var front = DesktopWindows.ActiveWindow();
                if (front != null && windows.Contains(front.Handle)) return null;
                return "Multiple " + label + " windows are open. Which one do you want — say a tab name, or bring one forward.";
            }
            if (windows.Count == 1)
            {
                return DesktopWindows.TryActivate(windows[0], stopping)
                    ? null : label + " is already open, though Windows kept the current window in front.";
            }
            if (!VoiceMediaDesktop.OpenBrowserWindow(browser, stopping))
            {
                return DesktopWindows.FindWindow(browser) != IntPtr.Zero
                    ? label + " opened, though Windows kept the current window in front."
                    : "I couldn't open " + label + ".";
            }
            return null;
        }
    }
}
