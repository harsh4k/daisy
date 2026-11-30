using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Oliver.Voice
{
    internal enum MusicService { None, YouTube, Spotify }
    internal enum MediaOperation { Brave, Open, Search, Play, Library, First, Next, Previous, Toggle, MissingQuery }

    internal sealed class MediaCommand
    {
        public readonly MediaOperation Operation;
        public readonly MusicService Service;
        public readonly string Query;

        public MediaCommand(MediaOperation operation, MusicService service = MusicService.None, string query = null)
        {
            Operation = operation;
            Service = service;
            Query = query;
        }
    }

    internal static class VoiceMediaIntent
    {
        private const string Site = @"you\s*tube(?: music)?|spotify";
        private const string Browser = @"(?:(?:the|my) )?(?:brave(?: browser)?|(?:web )?browser)";
        private const string Playback = @"play|put on|watch|hear|listen to|cue up";
        private const string Open = @"(?:open|launch|start|bring up|pull up|switch to|go to|take me to)(?: the)? ";
        private static readonly Regex Chain = Pattern(@"\s*,?\s+(?:and\s+)?then\s+(?=open|launch|start|play|put on|watch|search|find|show|skip|next|previous)");
        private static readonly Regex OpeningStep = Pattern(@"\A(?<opening>" + Open +
            @"(?:brave(?: browser| app)?|(?:" + Site +
            @")(?: app)?)),?\s+(?:and\s+)?(?<rest>(?:open|play|put on|watch|search|find|show)\b.+)\z");
        private static readonly Regex OpenSite = Pattern(@"\A" + Open + @"(?<site>" + Site + @")(?: app)?\z");
        private static readonly Regex OpenBrave = Pattern(@"\A" + Open + @"(?:" + Browser + @"|brave app)\z");
        private static readonly Regex RouteSuffix = Pattern(
            @"(?:,? (?:on|in|using|via|through|with) " + Browser + @")\z");
        private static readonly Regex RoutePrefix = Pattern(
            @"\A(?:on|in|using|via|through) " + Browser + @"(?:,\s*| )");
        private static readonly Regex SitePrefix = Pattern(
            @"\A(?:on|in|using|via|through) (?<site>" + Site + @")(?:,\s*| )");
        private static readonly Regex SiteTransport = Pattern(@"\A(?<action>(?:" + Playback +
            @"|search(?: for)?|find|show me)) (?<query>.+?) (?:on|in|using|via|through|from) (?<site>" + Site + @")\z");
        private static readonly Regex SearchSite = Pattern(@"\Asearch (?<site>" + Site + @") for (?<query>.+)\z");
        private static readonly Regex Plain = Pattern(@"\A(?<action>" + Playback + @"|search(?: for)?|find|show me) (?<query>.+)\z");
        private static readonly Regex GetPlaying = Pattern(@"\Aget (?<song>.+?) (?:playing|started)(?= |\z)");
        private static readonly Regex Library = Pattern(@"\A(?:play|open|start) (?:(?:my|the|this|your) )?" +
            @"(?:spotify )?(?:library|liked songs|saved songs)(?: (?:in|on) spotify)?\z");
        private static readonly Regex First = Pattern(@"\A(?:play|open|watch) (?:the )?first(?: search)? (?:result|video)\z");
        private static readonly Regex Polite = Pattern(@"\A(?:(?:hey )?oliver[\s,.:!?]+)?(?:wake up and )?" +
            @"(?:(?:can|could|would|will) you |i(?:['’]d| would) like to |i (?:want|need) to |let['’]s )?(?:please )?");
        private static readonly Regex Tail = Pattern(@"(?:,? please)?[.!?]*\z");
        private static readonly Regex Reference = Pattern(
            @"\A(?:it|this(?: music| song| video| playlist| library)?|that(?: song| video| playlist)?|music)\z");
        private static readonly Regex ConversationTarget = Pattern(@"\A(?:me|you|us|oliver)(?: right now| clearly| now)?\z");
        private static readonly Regex NamedMedia = Pattern(
            @"\A(?:(?:(?:my|the) )?(?:song|track|playlist|video) (?:called|named) |(?:my|the) (?:song|track|playlist|video) )");

        public static List<MediaCommand> Parse(string text, MusicService context)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 1200) return null;
            var result = new List<MediaCommand>();
            foreach (var clause in Chain.Split(Polite.Replace(Regex.Replace(text, @"\s+", " ").Trim(), "", 1)))
            {
                var segment = Normalize(clause);
                var combined = OpeningStep.Match(segment);
                while (combined.Success)
                {
                    if (!Append(result, ParseOne(combined.Groups["opening"].Value, context), ref context))
                        return null;
                    segment = Normalize(combined.Groups["rest"].Value);
                    combined = OpeningStep.Match(segment);
                }
                if (!Append(result, ParseOne(segment, context), ref context)) return null;
            }
            return result;
        }

        private static bool Append(List<MediaCommand> result, MediaCommand command, ref MusicService context)
        {
            if (command == null || result.Count >= 4) return false;
            result.Add(command);
            if (command.Service != MusicService.None) context = command.Service;
            return true;
        }

        private static MediaCommand ParseOne(string text, MusicService context)
        {
            if (OpenBrave.IsMatch(text)) return new MediaCommand(MediaOperation.Brave);
            text = RouteSuffix.Replace(RoutePrefix.Replace(text, "", 1), "", 1);
            var prefix = SitePrefix.Match(text);
            if (prefix.Success)
            {
                context = Service(prefix.Groups["site"].Value);
                text = text.Substring(prefix.Length).TrimStart();
            }
            text = GetPlaying.Replace(text, "play ${song}", 1);
            var opened = OpenSite.Match(text);
            if (opened.Success) return new MediaCommand(MediaOperation.Open, Service(opened.Groups["site"].Value));
            if (Library.IsMatch(text))
                return new MediaCommand(MediaOperation.Library, MusicService.Spotify,
                    text.StartsWith("open ", StringComparison.OrdinalIgnoreCase) ? null : "play");
            if (First.IsMatch(text)) return new MediaCommand(MediaOperation.First,
                context == MusicService.None ? MusicService.YouTube : context);

            var lower = text.ToLowerInvariant();
            if (lower == "skip" || lower == "next track" || lower == "next song" || lower == "skip this song")
                return new MediaCommand(MediaOperation.Next);
            if (lower == "previous track" || lower == "previous song" || lower == "go back a song")
                return new MediaCommand(MediaOperation.Previous);
            if (lower == "toggle playback" || lower == "play or pause" || lower == "play pause")
                return new MediaCommand(MediaOperation.Toggle);

            var search = SearchSite.Match(text);
            if (search.Success) return ForQuery("search", search.Groups["query"].Value, Service(search.Groups["site"].Value));
            var targeted = SiteTransport.Match(text);
            if (targeted.Success)
                return ForQuery(targeted.Groups["action"].Value, targeted.Groups["query"].Value,
                    Service(targeted.Groups["site"].Value));
            var plain = Plain.Match(text);
            if (!plain.Success) return null;
            var action = plain.Groups["action"].Value;
            if (context == MusicService.None && !IsPlayback(action)) return null;
            return ForQuery(action, plain.Groups["query"].Value,
                context == MusicService.None ? MusicService.YouTube : context);
        }

        private static MediaCommand ForQuery(string action, string query, MusicService service)
        {
            query = query.Trim();
            if (query.Length == 0 || query.Length > 180) return null;
            if ((action.Equals("hear", StringComparison.OrdinalIgnoreCase) ||
                 action.Equals("listen to", StringComparison.OrdinalIgnoreCase)) &&
                ConversationTarget.IsMatch(query))
                return null;
            if (Reference.IsMatch(query))
                return new MediaCommand(MediaOperation.MissingQuery, service);
            query = NamedMedia.Replace(query, "", 1);
            if (query.Length == 0) return new MediaCommand(MediaOperation.MissingQuery, service);
            return new MediaCommand(IsPlayback(action) ? MediaOperation.Play : MediaOperation.Search, service, query);
        }

        private static bool IsPlayback(string value)
        {
            return value.Equals("play", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("put on", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("watch", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("hear", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("listen to", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("cue up", StringComparison.OrdinalIgnoreCase);
        }

        private static MusicService Service(string value)
        {
            return value.Equals("spotify", StringComparison.OrdinalIgnoreCase) ? MusicService.Spotify : MusicService.YouTube;
        }

        private static string Normalize(string text)
        {
            return Tail.Replace(Polite.Replace(text.Trim(), "", 1), "", 1).Trim();
        }

        private static Regex Pattern(string value)
        {
            return new Regex(value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }
}
