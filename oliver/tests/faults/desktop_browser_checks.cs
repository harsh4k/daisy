using System;
using System.Threading;

namespace Oliver.Voice
{
    public static class DesktopBrowserChecks
    {
        public static void Run()
        {
            var voice = new VoiceConversation(null);
            var youtube = voice.Reply("Oliver, could you open Brave, then open YouTube and search Veritasium's channel?",
                CancellationToken.None);
            if (youtube.Speech != "Searching YouTube." || youtube.AfterSpeech == null)
                throw new InvalidOperationException("The compound YouTube channel search did not route to browser search.");
            var plan = VoiceMediaIntent.Parse("open Brave then open YouTube and search for the channel Veritasium",
                MusicService.None);
            if (plan == null || plan.Count != 3 || !VoiceMediaSession.SkipsOpening(plan, 0) ||
                !VoiceMediaSession.SkipsOpening(plan, 1) || plan[2].Query != "the channel Veritasium")
                throw new InvalidOperationException("YouTube search did not preserve the channel query in a single navigation.");

            var site = new WebsiteNavigation();
            var netflix = site.Resolve("Could you open Netflix in Brave and find Stranger Things for me please?");
            if (netflix == null || netflix.Name != "Netflix" || netflix.Browser != "brave" ||
                netflix.Address.AbsoluteUri != "https://www.netflix.com/search?q=Stranger%20Things")
                throw new InvalidOperationException("The chained Netflix search lost its browser or title.");
            var encoded = site.Resolve("Search Netflix for Lupin & the others.");
            if (encoded == null || encoded.Address.AbsoluteUri != "https://www.netflix.com/search?q=Lupin%20%26%20the%20others" ||
                !WebsiteNavigation.MatchesObservedPage(encoded.Address,
                    new Uri("https://www.netflix.com/search?q=Lupin+%26+the+others")) ||
                WebsiteNavigation.MatchesObservedPage(encoded.Address, new Uri("https://www.netflix.com/login")) ||
                WebsiteNavigation.MatchesObservedPage(encoded.Address, new Uri("https://www.netflix.com/search?q=Unrelated")))
                throw new InvalidOperationException("Netflix search did not validate the actual observed result URL.");
            foreach (var unsafeAddress in new[] { "https://www.netflix.com/search?q=x&redirect=https://example.org/",
                "https://www.netflix.com/search?q=x#extra", "https://www.netflix.com/search?q=x&q=y",
                "https://www.netflix.com.example.org/search?q=x", "https://www.netflix.com/search?q=%0D%0A",
                "https://www.youtube.com/results?search_query=x&extra=1", "https://www.youtube.com/redirect?q=x" })
                if (WebsiteNavigation.IsTrustedStart(new Uri(unsafeAddress)))
                    throw new InvalidOperationException("The browser dispatcher accepted extra or unrelated parameters.");
            if (!WebsiteNavigation.IsTrustedStart(VoiceMediaDesktop.YouTubeResults("Earth & Moon")) ||
                !WebsiteNavigation.MatchesObservedPage(VoiceMediaDesktop.YouTubeResults("Earth & Moon"),
                    new Uri("https://www.youtube.com/results?search_query=Earth+%26+Moon")))
                throw new InvalidOperationException("YouTube search URL encoding was not preserved.");
            var instagram = voice.Reply("Oliver, please open Instagram in Chrome.", CancellationToken.None);
            if (instagram.Speech != "Opening Instagram." || instagram.AfterSpeech == null ||
                site.Resolve("Don't search Netflix for Lupin") != null || site.Resolve("Search Netflix for it") != null)
                throw new InvalidOperationException("Instagram navigation or negative-search handling misrouted.");
            var notion = site.Resolve("Open Notion on my browser.");
            if (notion == null || notion.Name != "Notion" || !WebsiteNavigation.MatchesObservedPage(notion.Address,
                    new Uri("https://www.notion.com/")) || site.Resolve("Open Notion.") != null)
                throw new InvalidOperationException("Browsing Notion did not preserve the native app route.");
        }
    }
}
