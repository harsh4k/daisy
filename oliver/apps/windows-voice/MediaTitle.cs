using System;
using System.Text;
using System.Text.RegularExpressions;

namespace Oliver.Voice
{
    internal sealed class MediaTitle
    {
        private static readonly Regex Credit = new Regex(@"\A(?<title>.+) by (?<artist>.+)\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex Marks = new Regex(@"\p{M}", RegexOptions.CultureInvariant);
        private static readonly Regex Separators = new Regex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant);
        public readonly string Title;
        public readonly string Artist;
        public readonly string Literal;

        public MediaTitle(string query)
        {
            Literal = query;
            var parts = Credit.Match(query);
            Title = parts.Success ? parts.Groups["title"].Value.Trim() : query;
            Artist = parts.Success ? parts.Groups["artist"].Value.Trim() : null;
        }

        internal int YouTubeScore(string result)
        {
            var tokens = Normalize(result);
            var title = Normalize(Title);
            var query = Normalize(Literal);
            var literalMatch = Contains(tokens, query);
            if (!literalMatch && (!Contains(tokens, title) ||
                (Artist != null && !Contains(tokens, Normalize(Artist))))) return 0;
            foreach (var version in new[] { "cover", "karaoke", "reaction", "tutorial" })
            {
                if (Contains(tokens, version) && !Contains(query, version)) return 0;
            }
            if (tokens == query) return 6;
            if (Contains(tokens, "official music video")) return 4;
            if (literalMatch && Artist != null) return 4;
            if (Contains(tokens, "official video") || Contains(tokens, "official audio")) return 3;
            return 2;
        }

        private static bool Contains(string text, string phrase)
        {
            return phrase.Length > 0 && (" " + text + " ").IndexOf(" " + phrase + " ", StringComparison.Ordinal) >= 0;
        }

        private static string Normalize(string text)
        {
            return Separators.Replace(Marks.Replace(text.Normalize(NormalizationForm.FormD), "").ToLowerInvariant(), " ").Trim();
        }
    }
}
