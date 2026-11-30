using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    internal sealed class WebsiteNavigation
    {
        private const string Browsers = @"(?:brave|google chrome|chrome|microsoft edge|edge)(?: browser)?";
        private const string Polite = @"\A(?:(?:hey )?oliver[ ,.:!?–—-]+)?(?:(?:can|could|would) you |i(?:['’]d| would) like to )?(?:please )?";
        private const string OpenVerb = @"(?<verb>open|pull up|go to|take me to|visit|bring up) ";
        private const string BrowserRoute = @"(?: (?:on|in|using|with|through) (?<browser>(?:(?:the|my) )?(?:" +
            Browsers + @"|(?:web )?browser)))?";
        private const string Tail = @"(?:,? for me)?(?:,? please)?[.!?]*\z";
        private const string SearchVerb = @"(?:search(?: for)?|find|look (?:up|for)|show me) ";
        private static readonly Regex Open = Pattern(Polite + OpenVerb + @"(?<name>[\p{L}\p{N} .-]{1,80}?)" + BrowserRoute + Tail);
        private static readonly Regex OpenThenSearch = Pattern(Polite + OpenVerb + @"netflix" + BrowserRoute +
            @",? (?:and then |then |and )" + SearchVerb + @"(?<query>.+?)" + Tail);
        private static readonly Regex SearchNetflix = Pattern(Polite + @"(?:(?:search|look on) netflix for (?<query>.+?)|" +
            SearchVerb + @"(?<query>.+?) (?:in|on) netflix)" + BrowserRoute + Tail);
        private static readonly Regex FollowUpSearch = Pattern(Polite + SearchVerb + @"(?<query>.+?)" + Tail);
        private static readonly Regex Reference = Pattern(@"\A(?:it|this|that|there|something)\z");
        private static readonly Regex Change = Pattern(Polite +
            @"(?:use|switch to) (?<browser>" + Browsers + @")(?: instead)?[.!?]*\z");
        private static readonly IDictionary<string, Uri> Sites = new Dictionary<string, Uri>(StringComparer.OrdinalIgnoreCase)
        {
            { "Netflix", new Uri("https://www.netflix.com/") },
            { "Instagram", new Uri("https://www.instagram.com/") },
            { "Notion", new Uri("https://www.notion.so/") },
            { "Figma", new Uri("https://www.figma.com/") },
            { "GitHub", new Uri("https://github.com/") },
        };
        private Request last;

        internal sealed class Request
        {
            public readonly string Name;
            public readonly Uri Address;
            public readonly string Browser;

            public Request(string name, Uri address, string browser)
            {
                Name = name;
                Address = address;
                Browser = browser;
            }
        }

        public void Reset() { last = null; }

        internal Request Resolve(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 1200) return null;
            var normalized = Regex.Replace(text ?? "", @"\s+", " ").Trim();
            var match = OpenThenSearch.Match(normalized);
            if (!match.Success) match = SearchNetflix.Match(normalized);
            if (match.Success) return ResolveNetflixSearch(match.Groups["query"].Value, BrowserName(match.Groups["browser"].Value));

            match = Open.Match(normalized);
            if (match.Success)
            {
                var name = Sites.Keys.FirstOrDefault(key => key.Equals(match.Groups["name"].Value, StringComparison.OrdinalIgnoreCase));
                if (name == null) return null;
                var route = match.Groups["browser"];
                var verb = match.Groups["verb"].Value.ToLowerInvariant();
                if ((name == "Figma" || name == "Notion") && !route.Success &&
                    (verb == "open" || verb == "bring up" || verb == "pull up")) return null;
                return last = new Request(name, Sites[name], BrowserName(route.Value));
            }

            match = Change.Match(normalized);
            if (match.Success && last != null)
                return last = new Request(last.Name, last.Address, BrowserName(match.Groups["browser"].Value));
            if (last == null || last.Name != "Netflix") return null;
            match = FollowUpSearch.Match(normalized);
            return match.Success ? ResolveNetflixSearch(match.Groups["query"].Value, last.Browser) : null;
        }

        private Request ResolveNetflixSearch(string query, string browser)
        {
            query = query.Trim();
            if (!IsSearchText(query)) return null;
            return last = new Request("Netflix", new Uri(Sites["Netflix"], "search?q=" + Uri.EscapeDataString(query)), browser);
        }

        public VoiceReply Plan(string text)
        {
            var request = Resolve(text);
            if (request == null) return null;
            var action = SearchValue(request.Address) == null ? "Opening " : "Searching ";
            return new VoiceReply(action + request.Name + ".", stopping => Execute(request, stopping));
        }

        private static string Execute(Request request, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            var browser = request.Browser ?? VoiceMediaDesktop.ChooseBrowser(false, DesktopWindows.ForegroundProcess(),
                VoiceMediaDesktop.BrowserHasWindow);
            var result = BrowserSiteNavigation.Open(request.Address, browser,
                () => VoiceMediaDesktop.OpenTrustedWebsite(request.Address, browser), stopping);
            if (result == BrowserNavigationResult.Verified) return null;
            if (result == BrowserNavigationResult.Unavailable)
                return "I couldn't open " + request.Name + " in " + BrowserLabel(browser) + ".";
            if (SearchValue(request.Address) != null)
                return "I couldn't verify the Netflix search. Check that you're signed in to Netflix.";
            return "I couldn't verify " + request.Name + " in " + BrowserLabel(browser) + ".";
        }

        internal static bool IsTrustedStart(Uri address)
        {
            return IsSafeAddress(address) && (Sites.Values.Any(site =>
                site.AbsoluteUri.Equals(address.AbsoluteUri, StringComparison.Ordinal)) || SearchValue(address) != null);
        }

        internal static bool MatchesObservedPage(Uri expected, Uri observed)
        {
            if (!SharesSite(expected, observed)) return false;
            var search = SearchValue(expected);
            return search == null || string.Equals(search, SearchValue(observed), StringComparison.Ordinal);
        }

        internal static bool SharesSite(Uri expected, Uri observed)
        {
            if (!IsTrustedStart(expected) || !IsSafeAddress(observed)) return false;
            var target = WebsiteHost(expected.Host);
            var current = WebsiteHost(observed.Host);
            return target.Equals(current, StringComparison.OrdinalIgnoreCase) || target == "notion.so" && current == "notion.com";
        }

        private static bool IsSafeAddress(Uri address)
        {
            return address != null && address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttps &&
                address.IsDefaultPort && address.UserInfo.Length == 0 && address.Fragment.Length == 0;
        }

        private static string SearchValue(Uri address)
        {
            if (!IsSafeAddress(address)) return null;
            var host = WebsiteHost(address.Host);
            string prefix;
            if (host == "netflix.com" && address.AbsolutePath == "/search") prefix = "?q=";
            else if (host == "youtube.com" && address.AbsolutePath == "/results") prefix = "?search_query=";
            else return null;
            var query = address.Query;
            if (query.Length > 2400 || !query.StartsWith(prefix, StringComparison.Ordinal) || query.IndexOf('&') >= 0)
                return null;
            var value = Uri.UnescapeDataString(query.Substring(prefix.Length).Replace("+", " "));
            return IsSearchText(value) ? value : null;
        }

        private static bool IsSearchText(string text)
        {
            return !string.IsNullOrWhiteSpace(text) && text.Length <= 180 && !text.Any(char.IsControl) && !Reference.IsMatch(text);
        }

        private static string WebsiteHost(string host)
        {
            return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host.Substring(4) : host;
        }

        private static string BrowserName(string value)
        {
            if (Regex.IsMatch(value, @"\bbrave\b", RegexOptions.IgnoreCase)) return "brave";
            if (Regex.IsMatch(value, @"\bchrome\b", RegexOptions.IgnoreCase)) return "chrome";
            if (Regex.IsMatch(value, @"\bedge\b", RegexOptions.IgnoreCase)) return "msedge";
            return null;
        }

        internal static string BrowserLabel(string browser)
        {
            if (browser == "brave") return "Brave";
            return browser == "msedge" ? "Edge" : "Chrome";
        }

        private static Regex Pattern(string pattern)
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }
}

