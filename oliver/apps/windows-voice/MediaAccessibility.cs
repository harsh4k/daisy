using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    internal static class MediaAccessibility
    {
        private static readonly Regex VideoId = new Regex(@"\A[A-Za-z0-9_-]{11}\z",
            RegexOptions.CultureInvariant);
        private static readonly Uri SpotifyDesktopPage = new Uri("https://xpui.app.spotify.com/index.html");
        private static readonly string[] Browsers = { "brave", "chrome", "msedge" };
        private static readonly string[] BraveOnly = { "brave" };
        private static readonly string[] SpotifyOnly = { "Spotify" };

        public static bool OpenYouTubeResult(Uri expectedSearch, bool brave, CancellationToken stopping,
                                             bool firstResult = false)
        {
            var title = new MediaTitle(Parameter(expectedSearch, "search_query") ?? "");
            return WaitForControl((window, process, document) =>
            {
                if (!IsBrowser(process) || !SamePage(PageAddress(document), expectedSearch)) return false;
                int count = 0, rating = 0;
                object best = null;
                foreach (var link in Nodes(document, "Hyperlink", "AutomationIdProperty", "video-title"))
                {
                    if (++count > 16) break;
                    var current = FocusedTextTarget.Get(link, "Current");
                    if (!IsYouTubeVideo(PageAddress(link))) continue;
                    var name = Text(current, "Name");
                    if (firstResult && name.Length > 0) return Invoke(window, link, stopping);
                    var score = title.YouTubeScore(name);
                    if (score <= rating) continue;
                    best = link;
                    rating = score;
                }
                return best != null && Invoke(window, best, stopping);
            }, brave ? BraveOnly : Browsers, stopping);
        }

        public static bool PlaySpotifyResult(Uri expectedSearch, string query, bool desktop, bool brave,
                                             CancellationToken stopping)
        {
            return WaitForControl((window, process, document) =>
            {
                var native = IsSpotify(process);
                if (native)
                {
                    var title = Text(FocusedTextTarget.Get(document, "Current"), "Name");
                    if (!SamePage(PageAddress(document), SpotifyDesktopPage) || !MatchesSpotifySearch(title, query))
                        return false;
                }
                else if (!IsBrowser(process) || !SamePage(PageAddress(document), expectedSearch)) return false;
                return Play(window, document, new MediaTitle(query), true, stopping);
            }, desktop ? SpotifyOnly : brave ? BraveOnly : Browsers, stopping);
        }

        public static bool PlaySpotifyLibrary(Uri expected, bool desktop, bool brave, CancellationToken stopping)
        {
            return WaitForControl((window, process, document) =>
            {
                var page = PageAddress(document);
                if (IsSpotify(process))
                {
                    if (!SamePage(page, SpotifyDesktopPage) ||
                        Text(FocusedTextTarget.Get(document, "Current"), "Name") != "Spotify – Liked Songs") return false;
                }
                else if (!IsBrowser(process) || !SamePage(page, expected)) return false;
                return Play(window, document, new MediaTitle("Liked Songs"), false, stopping);
            }, desktop ? SpotifyOnly : brave ? BraveOnly : Browsers, stopping);
        }

        internal static bool MatchesSpotifySearch(string title, string query)
        {
            return title.Equals("Search for " + query.Replace(" ", "+") + " | Spotify",
                                StringComparison.OrdinalIgnoreCase) ||
                   title.Equals("Search for " + query + " | Spotify", StringComparison.OrdinalIgnoreCase);
        }

        private static bool Play(IntPtr window, object document, MediaTitle title, bool search, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            var play = SpotifyButton(document, title.Literal, search);
            if (play == null && title.Artist != null)
                play = SpotifyButton(document, title.Title, search, title.Artist);
            if (play == null) return false;
            if (Text(FocusedTextTarget.Get(play, "Current"), "Name").StartsWith("Pause ", StringComparison.Ordinal))
                return true;
            return Invoke(window, play, stopping);
        }

        internal static object SpotifyButton(object document, string title, bool search, string artist = null)
        {
            var walkerType = FocusedTextTarget.AutomationType("TreeWalker");
            var walker = walkerType.GetField("RawViewWalker").GetValue(null);
            var parent = walkerType.GetMethod("GetParent", new[] { FocusedTextTarget.AutomationType("AutomationElement") });
            var buttons = Nodes(document, "Button", "NameProperty", "Play " + title, "Pause " + title);
            foreach (var node in buttons)
            {
                var current = FocusedTextTarget.Get(node, "Current");
                if (!(bool)FocusedTextTarget.Get(current, "IsEnabled") ||
                    (bool)FocusedTextTarget.Get(current, "IsOffscreen")) continue;
                var ancestor = node;
                bool verifiedArtist = artist == null;
                for (int level = 0; level < 12; level++)
                {
                    ancestor = parent.Invoke(walker, new[] { ancestor });
                    if (ancestor == null) break;
                    current = FocusedTextTarget.Get(ancestor, "Current");
                    if (!verifiedArtist && Text(current, "LocalizedControlType") == "row")
                    {
                        foreach (var credit in Nodes(ancestor, "Hyperlink", "NameProperty", artist))
                        {
                            verifiedArtist = true;
                            break;
                        }
                    }
                    if (search && verifiedArtist && Text(current, "AutomationId") == "searchPage") return node;
                    if (!search && Text(current, "LocalizedControlType") == "main") return node;
                }
            }
            return null;
        }

        private static bool Invoke(IntPtr window, object element, CancellationToken stopping)
        {
            var pattern = FocusedTextTarget.Pattern(element, "InvokePattern");
            if (pattern == null || !(bool)FocusedTextTarget.Get(FocusedTextTarget.Get(element, "Current"), "IsEnabled"))
                return false;
            stopping.ThrowIfCancellationRequested();
            if (window != GetForegroundWindow()) SetForegroundWindow(window);
            pattern.GetType().GetMethod("Invoke").Invoke(pattern, null);
            return true;
        }

        internal static bool BrowserShowsWebsite(Uri address, string browser, CancellationToken stopping)
        {
            return WaitForControl((window, process, document) =>
                WebsiteNavigation.MatchesObservedPage(address, PageAddress(document)), new[] { browser }, stopping, 3500);
        }

        private static bool WaitForControl(Func<IntPtr, string, object, bool> operation, string[] applications,
                                           CancellationToken stopping, int timeoutMilliseconds = 10000)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < timeoutMilliseconds)
            {
                stopping.ThrowIfCancellationRequested();
                try
                {
                    var front = GetForegroundWindow();
                    uint pid;
                    if (front != IntPtr.Zero && GetWindowThreadProcessId(front, out pid) != 0)
                    {
                        string name;
                        using (var process = Process.GetProcessById((int)pid)) name = process.ProcessName;
                        if (Array.Exists(applications, app => app.Equals(name, StringComparison.OrdinalIgnoreCase)) &&
                            InWindow(front, name, operation)) return true;
                    }
                    foreach (var name in applications)
                    {
                        var processes = Process.GetProcessesByName(name);
                        try
                        {
                            foreach (var process in processes)
                            {
                                var window = process.MainWindowHandle;
                                if (window != IntPtr.Zero && window != front && InWindow(window, name, operation))
                                    return true;
                            }
                        }
                        finally { foreach (var process in processes) process.Dispose(); }
                    }
                }
                catch (TargetInvocationException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (COMException) { }
                catch (TypeLoadException) { return false; }
                catch (IOException) { return false; }
                if (stopping.WaitHandle.WaitOne(200)) stopping.ThrowIfCancellationRequested();
            }
            return false;
        }

        private static bool InWindow(IntPtr window, string process, Func<IntPtr, string, object, bool> operation)
        {
            var root = FocusedTextTarget.AutomationType("AutomationElement").GetMethod("FromHandle")
                .Invoke(null, new object[] { window });
            int count = 0;
            foreach (var document in Nodes(root, "Document"))
            {
                if (++count > 6) break;
                if (operation(window, process, document)) return true;
            }
            return false;
        }

        internal static IEnumerable Nodes(object root, string role, string filterProperty = null, string value = null,
                                         string alternateValue = null)
        {
            if (root == null) return Array.Empty<object>();
            var element = FocusedTextTarget.AutomationType("AutomationElement");
            var property = element.GetField("ControlTypeProperty").GetValue(null);
            var type = FocusedTextTarget.AutomationType("ControlType").GetField(role).GetValue(null);
            var propertyCondition = FocusedTextTarget.AutomationType("PropertyCondition");
            var condition = Activator.CreateInstance(propertyCondition, property, type);
            if (filterProperty != null)
            {
                var conditionType = FocusedTextTarget.AutomationType("Condition");
                var flags = Enum.Parse(FocusedTextTarget.AutomationType("PropertyConditionFlags"), "IgnoreCase");
                var filter = element.GetField(filterProperty).GetValue(null);
                var match = Activator.CreateInstance(propertyCondition, filter, value, flags);
                if (alternateValue != null)
                {
                    var alternatives = Array.CreateInstance(conditionType, 2);
                    alternatives.SetValue(match, 0);
                    alternatives.SetValue(Activator.CreateInstance(propertyCondition, filter, alternateValue, flags), 1);
                    match = Activator.CreateInstance(FocusedTextTarget.AutomationType("OrCondition"),
                        new object[] { alternatives });
                }
                var both = Array.CreateInstance(conditionType, 2);
                both.SetValue(condition, 0);
                both.SetValue(match, 1);
                condition = Activator.CreateInstance(FocusedTextTarget.AutomationType("AndCondition"), new object[] { both });
            }
            var scope = Enum.Parse(FocusedTextTarget.AutomationType("TreeScope"), "Descendants");
            return (IEnumerable)element.GetMethod("FindAll").Invoke(root, new[] { scope, condition });
        }

        internal static Uri PageAddress(object element)
        {
            var id = FocusedTextTarget.AutomationType("ValuePattern").GetField("ValueProperty").GetValue(null);
            var args = new[] { id, true };
            var method = element.GetType().GetMethod("GetCurrentPropertyValue", new[] { id.GetType(), typeof(bool) });
            var raw = method.Invoke(element, args) as string;
            Uri uri;
            return Uri.TryCreate(raw, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps &&
                uri.IsDefaultPort && uri.UserInfo.Length == 0 ? uri : null;
        }

        internal static bool SamePage(Uri actual, Uri expected)
        {
            if (actual == null || actual.Scheme != expected.Scheme || actual.Host != expected.Host ||
                !actual.IsDefaultPort || actual.UserInfo.Length != 0 ||
                !string.Equals(Uri.UnescapeDataString(actual.AbsolutePath), Uri.UnescapeDataString(expected.AbsolutePath),
                               StringComparison.Ordinal)) return false;
            if (expected.Host == "www.youtube.com")
                return string.Equals(Parameter(actual, "search_query"), Parameter(expected, "search_query"),
                                     StringComparison.Ordinal);
            return true;
        }

        internal static bool IsYouTubeVideo(Uri uri)
        {
            return uri != null && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
                uri.UserInfo.Length == 0 && uri.Host == "www.youtube.com" && uri.AbsolutePath == "/watch" &&
                VideoId.IsMatch(Parameter(uri, "v") ?? "");
        }

        private static string Parameter(Uri uri, string name)
        {
            foreach (var part in uri.Query.TrimStart('?').Split('&'))
            {
                var pair = part.Split(new[] { '=' }, 2);
                if (pair.Length == 2 && pair[0] == name)
                    return Uri.UnescapeDataString(pair[1].Replace("+", " "));
            }
            return null;
        }

        private static string Text(object value, string property)
        {
            return FocusedTextTarget.Get(value, property) as string ?? "";
        }

        private static bool IsBrowser(string process)
        {
            return Array.Exists(Browsers, app => app.Equals(process, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsSpotify(string process)
        {
            return process.Equals("Spotify", StringComparison.OrdinalIgnoreCase);
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    }
}
