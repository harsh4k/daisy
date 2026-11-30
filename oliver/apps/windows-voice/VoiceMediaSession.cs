using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    internal sealed class VoiceMediaSession
    {
        private static readonly Regex Imperative = new Regex(@"\A(?:open|close|launch|start|stop|pause|resume|search|find|delete|send|buy)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ExplicitBrave = new Regex(
            @"\b(?:on|in|via|using|through|with) (?:the |my )?brave(?: browser)?\b", RegexOptions.IgnoreCase);
        private readonly VoiceMediaDesktop desktop = new VoiceMediaDesktop();
        private MusicService context;
        private MusicService searchedService;
        private string searchQuery;
        private string searchBrowser;
        private bool needsQuery;

        public void Reset()
        {
            context = searchedService = MusicService.None;
            searchQuery = searchBrowser = null;
            needsQuery = false;
        }

        public VoiceReply Plan(string text)
        {
            var steps = VoiceMediaIntent.Parse(text, context);
            if (steps == null && needsQuery && text.Length <= 180 && !Imperative.IsMatch(text))
                steps = VoiceMediaIntent.Parse("play " + text, context);
            if (steps == null) return null;
            var lastIndex = steps.Count - 1;
            var last = steps[lastIndex];
            if (steps.Count == 1 && last.Operation == MediaOperation.MissingQuery &&
                searchedService == last.Service && searchQuery != null)
                steps[lastIndex] = last = new MediaCommand(MediaOperation.First, last.Service);
            if (steps.Count == 1 && last.Operation == MediaOperation.MissingQuery)
            {
                context = last.Service;
                needsQuery = true;
                return new VoiceReply("What song or playlist should I play?");
            }
            if (steps.Count == 1 && last.Operation == MediaOperation.First &&
                (searchQuery == null || searchedService != last.Service))
                return new VoiceReply("Tell me what to search for first.");
            var preferBrave = ExplicitBrave.IsMatch(text) || steps.Exists(step => step.Operation == MediaOperation.Brave);
            return new VoiceReply(Acknowledge(last), stopping => Run(steps, preferBrave, stopping));
        }

        private string Run(List<MediaCommand> steps, bool preferBrave, CancellationToken stopping)
        {
            needsQuery = false;
            var browser = VoiceMediaDesktop.ChooseBrowser(preferBrave, DesktopWindows.ForegroundProcess(),
                VoiceMediaDesktop.BrowserHasWindow);
            for (int index = 0; index < steps.Count; index++)
            {
                stopping.ThrowIfCancellationRequested();
                var step = steps[index];
                if (SkipsOpening(steps, index)) continue;
                var issue = Execute(step, browser, stopping);
                if (issue != null) return issue;
                if (step.Service != MusicService.None) context = step.Service;
            }
            return null;
        }

        internal static bool SkipsOpening(List<MediaCommand> steps, int index)
        {
            if (index + 1 >= steps.Count) return false;
            var step = steps[index];
            var next = steps[index + 1];
            if (step.Operation == MediaOperation.Brave && next.Service == MusicService.YouTube) return true;
            return step.Operation == MediaOperation.Open && next.Service == step.Service &&
                (next.Operation == MediaOperation.Play || next.Operation == MediaOperation.Search ||
                 next.Operation == MediaOperation.Library);
        }

        private string Execute(MediaCommand step, string browser, CancellationToken stopping)
        {
            var service = ServiceName(step.Service);
            switch (step.Operation)
            {
                case MediaOperation.Brave:
                    return desktop.OpenBrave() ? null : "I couldn't find Brave on this laptop.";
                case MediaOperation.Open:
                    if (!desktop.Open(step.Service, browser)) return "I couldn't open " + service + ".";
                    if (searchedService == step.Service)
                    {
                        searchedService = MusicService.None;
                        searchQuery = searchBrowser = null;
                    }
                    return null;
                case MediaOperation.Search:
                case MediaOperation.Play:
                    if (step.Service == MusicService.YouTube)
                    {
                        var navigation = desktop.SearchYouTube(step.Query, browser, stopping);
                        if (navigation == BrowserNavigationResult.Unverified)
                            return "I couldn't verify the YouTube search.";
                        if (navigation == BrowserNavigationResult.Unavailable)
                            return "I couldn't open the search in YouTube.";
                    }
                    else if (!desktop.Search(step.Service, step.Query, browser))
                        return "I couldn't open the search in " + service + ".";
                    context = searchedService = step.Service;
                    searchQuery = step.Query;
                    searchBrowser = browser;
                    if (step.Operation == MediaOperation.Play &&
                        !VoiceMediaDesktop.PlayResult(step.Service, step.Query, stopping, browser: searchBrowser)) return ResultsOnly(service);
                    return null;
                case MediaOperation.First:
                    if (searchQuery == null || searchedService != step.Service) return "Tell me what to search for first.";
                    return VoiceMediaDesktop.PlayResult(step.Service, searchQuery, stopping, firstResult: true, browser: searchBrowser)
                        ? null : ResultsOnly(service);
                case MediaOperation.Library:
                    if (!desktop.OpenLibrary()) return "I couldn't open your Spotify library.";
                    context = MusicService.Spotify;
                    if (step.Query != null && !VoiceMediaDesktop.PlayLibrary(stopping))
                        return "I opened Liked Songs. I couldn't find a Play button I could verify.";
                    return null;
                case MediaOperation.MissingQuery:
                    context = step.Service;
                    if (searchQuery != null && searchedService == step.Service)
                        return VoiceMediaDesktop.PlayResult(step.Service, searchQuery, stopping, browser: searchBrowser)
                            ? null : ResultsOnly(service);
                    needsQuery = true;
                    return "What song or playlist should I play?";
                case MediaOperation.Next:
                case MediaOperation.Previous:
                case MediaOperation.Toggle:
                    return FocusedTextTarget.SendMediaKey(step.Operation) ? null : "Windows didn't accept the playback key.";
                default:
                    return "I couldn't handle that playback request.";
            }
        }

        private static string ResultsOnly(string service)
        {
            return "The " + service + " results are open. I couldn't select a playable match.";
        }

        private static string ServiceName(MusicService service)
        {
            return service == MusicService.Spotify ? "Spotify" : "YouTube";
        }

        private static string Acknowledge(MediaCommand step)
        {
            var service = ServiceName(step.Service);
            switch (step.Operation)
            {
                case MediaOperation.Brave: return "Opening Brave.";
                case MediaOperation.Open: return "Opening " + service + ".";
                case MediaOperation.Search: return "Searching " + service + ".";
                case MediaOperation.Play: return "Sure, I'll look for " + step.Query + " on " + service + ".";
                case MediaOperation.First: return "I'll try the first result.";
                case MediaOperation.Library: return step.Query == null ? "Opening your Liked Songs." : "I'll play your Liked Songs.";
                case MediaOperation.MissingQuery: return "Opening " + service + ".";
                case MediaOperation.Next: return "Next track.";
                case MediaOperation.Previous: return "Previous track.";
                default: return "Toggling playback.";
            }
        }
    }
}
