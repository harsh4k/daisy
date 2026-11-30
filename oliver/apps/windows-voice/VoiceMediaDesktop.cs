using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Win32;

namespace Oliver.Voice
{
    internal sealed class VoiceMediaDesktop
    {
        private static readonly Uri YouTubeHome = new Uri("https://www.youtube.com/");
        private static readonly Uri SpotifyLibrary = new Uri("https://open.spotify.com/collection/tracks");
        private static readonly string[] Browsers = { "brave", "chrome", "msedge" };
        private readonly Func<Uri, bool> openBrave;

        public VoiceMediaDesktop(Func<Uri, bool> openBrave = null)
        {
            this.openBrave = openBrave ?? LaunchBrave;
        }

        public bool OpenBrave() { return openBrave(null); }
        internal static bool OpenBraveDownloads()
        {
            return DesktopWindows.TryReuse("brave") && FocusedTextTarget.OpenBraveDownloads();
        }

        public bool Open(MusicService service, string browser = null)
        {
            return service == MusicService.YouTube ? OpenBrowser(YouTubeHome, browser) : OpenSpotifyApp();
        }

        public static Uri YouTubeResults(string query)
        {
            return new Uri(YouTubeHome, "results?search_query=" + Uri.EscapeDataString(query));
        }

        public static Uri SpotifyResults(string query)
        {
            return new Uri("https://open.spotify.com/search/" + Uri.EscapeDataString(query));
        }

        public bool Search(MusicService service, string query, string browser = null)
        {
            if (service == MusicService.Spotify && OpenSpotifyUri("spotify:search:" + Uri.EscapeDataString(query)))
                return true;
            return service == MusicService.YouTube ? OpenBrowser(YouTubeResults(query), browser) : openBrave(SpotifyResults(query));
        }

        public BrowserNavigationResult SearchYouTube(string query, string browser, CancellationToken stopping)
        {
            var target = YouTubeResults(query);
            return BrowserSiteNavigation.Open(target, browser, () => OpenTrustedWebsite(target, browser), stopping);
        }

        public bool OpenLibrary()
        {
            return OpenSpotifyUri("spotify:collection:tracks") || openBrave(SpotifyLibrary);
        }

        private static bool OpenSpotifyUri(string address)
        {
            if (!SpotifyProtocolRegistered()) return false;
            using (Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })) { }
            return true;
        }

        public static bool PlayResult(MusicService service, string query, CancellationToken stopping,
            bool firstResult = false, string browser = null)
        {
            var brave = FindBrave() != null;
            return service == MusicService.YouTube
                ? MediaAccessibility.OpenYouTubeResult(YouTubeResults(query), browser == "brave" && brave, stopping, firstResult)
                : MediaAccessibility.PlaySpotifyResult(SpotifyResults(query), query, SpotifyProtocolRegistered(), brave, stopping);
        }

        internal static string ChooseBrowser(bool explicitBrave, string foreground, Func<string, bool> visible)
        {
            if (explicitBrave) return "brave";
            foreach (var browser in Browsers)
                if (string.Equals(browser, foreground, StringComparison.OrdinalIgnoreCase)) return browser;
            foreach (var browser in Browsers)
                if (visible(browser)) return browser;
            return "brave";
        }

        internal static bool BrowserHasWindow(string name)
        {
            return DesktopWindows.FindWindow(name) != IntPtr.Zero;
        }

        internal static bool OpenBrowserWindow(string browser, CancellationToken stopping)
        {
            if (!Array.Exists(Browsers, name => name == browser)) return false;
            var open = DesktopWindows.FindWindow(browser);
            if (open != IntPtr.Zero) return DesktopWindows.TryActivate(open, stopping);
            var executable = BrowserPath(Registry.CurrentUser, browser) ?? BrowserPath(Registry.LocalMachine, browser);
            stopping.ThrowIfCancellationRequested();
            return executable != null && LaunchChromium(executable, null) && DesktopWindows.WaitForActivation(browser, stopping);
        }

        internal static bool OpenTrustedWebsite(Uri address, string browser)
        {
            if (!WebsiteNavigation.IsTrustedStart(address) || !Array.Exists(Browsers, name => name == browser))
                return false;
            var executable = BrowserPath(Registry.CurrentUser, browser) ?? BrowserPath(Registry.LocalMachine, browser);
            return executable != null && LaunchChromium(executable, address);
        }

        private bool OpenBrowser(Uri address, string browser)
        {
            if (browser == null || browser == "brave") return openBrave(address);
            var executable = BrowserPath(Registry.CurrentUser, browser) ?? BrowserPath(Registry.LocalMachine, browser);
            return executable == null ? openBrave(address) : LaunchChromium(executable, address);
        }

        public static bool PlayLibrary(CancellationToken stopping)
        {
            return MediaAccessibility.PlaySpotifyLibrary(SpotifyLibrary, SpotifyProtocolRegistered(), FindBrave() != null, stopping);
        }

        private static bool SpotifyProtocolRegistered()
        {
            using (var protocol = Registry.ClassesRoot.OpenSubKey("spotify"))
                return protocol != null && protocol.GetValue("URL Protocol") != null;
        }

        private static bool OpenSpotifyApp()
        {
            var app = LocalDesktopApp.Find("Spotify");
            if (app != null) return app.Launch();
            return LaunchBrave(new Uri("https://open.spotify.com/"));
        }

        private static bool LaunchBrave(Uri address)
        {
            if (address != null && (address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort ||
                address.UserInfo.Length != 0 || (address.Host != YouTubeHome.Host && address.Host != SpotifyLibrary.Host)))
                return false;
            if (address == null) return OpenBrowserWindow("brave", CancellationToken.None);
            var executable = FindBrave();
            if (executable != null)
            {
                return LaunchChromium(executable, address);
            }
            using (Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })) { }
            return true;
        }

        private static string FindBrave()
        {
            return BrowserPath(Registry.CurrentUser, "brave") ?? BrowserPath(Registry.LocalMachine, "brave");
        }

        private static bool LaunchChromium(string executable, Uri address)
        {
            var launch = new ProcessStartInfo(executable) { UseShellExecute = false };
            if (address != null) launch.Arguments = "--new-tab \"" + address.AbsoluteUri + "\"";
            using (Process.Start(launch)) { }
            return true;
        }

        private static string BrowserPath(RegistryKey hive, string browser)
        {
            var name = browser + ".exe";
            using (var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + name))
            {
                var path = key == null ? null : key.GetValue(null) as string;
                if (string.IsNullOrWhiteSpace(path)) return null;
                path = path.Trim().Trim('"');
                return Path.IsPathRooted(path) && string.Equals(Path.GetFileName(path), name,
                    StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
            }
        }
    }
}
