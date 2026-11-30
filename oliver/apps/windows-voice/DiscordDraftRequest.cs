using System;
using System.Text;
using System.Text.RegularExpressions;

namespace Oliver.Voice
{
    internal sealed class DiscordDraftRequest
    {
        private const string Prefix = @"\A(?:oliver[ ,]+)?(?:(?:can|could|would) you )?(?:please )?";
        private const string Name = @"@?(?<recipient>[\p{L}\p{N}_](?:[\p{L}\p{M}\p{N}_. '\x2D]{0,78}?[\p{L}\p{M}\p{N}_])?)";
        private const string BodyPart = @"(?:\s*(?:,\s*)?(?:\s+(?:saying|that says)\s+|:\s*)(?<body>.*))?";
        private static readonly Regex[] Requests =
        {
            Pattern(Prefix + @"(?:open|start|launch|pull up|bring up|switch to) discord(?: app)?,? (?:and (?:then )?|then )(?:text|message|dm|write to) " +
                Name + @"(?:,\s*(?:a|my) friend(?: of mine)?)?" + BodyPart + @"[.!?]?\z"),
            Pattern(Prefix + @"(?:text|message|dm|write to) " + Name + @" (?:on|in) discord" + BodyPart + @"[.!?]?\z"),
            Pattern(Prefix + @"(?:write|draft|type) (?:a )?discord (?:message|reply) (?:to|for) " + Name + BodyPart + @"[.!?]?\z"),
        };
        private static readonly Regex Composer = Pattern(@"\Amessage @(?<recipient>[^\r\n]{1,80})\z");
        internal readonly string Recipient;
        internal readonly string Body;

        private DiscordDraftRequest(string recipient, string body) { Recipient = recipient; Body = body; }

        internal static DiscordDraftRequest Parse(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 3200) return null;
            foreach (var pattern in Requests)
            {
                var match = pattern.Match(text.Trim());
                if (!match.Success) continue;
                var recipient = match.Groups["recipient"].Value;
                if (string.Equals(recipient, "everyone", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(recipient, "here", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(recipient, "all", StringComparison.OrdinalIgnoreCase)) return null;
                return new DiscordDraftRequest(recipient, VoiceDraftFormatting.Format(match.Groups["body"].Value));
            }
            return null;
        }

        internal static bool MatchesComposer(string label, string recipient)
        {
            var match = Composer.Match((label ?? "").Trim());
            return match.Success && string.Equals(Normalize(match.Groups["recipient"].Value), Normalize(recipient),
                StringComparison.OrdinalIgnoreCase);
        }

        internal static bool MatchesSuggestion(string label, string recipient)
        {
            var normalized = Normalize(label);
            var name = Normalize(recipient);
            return name.Length > 0 && (string.Equals(normalized, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, "@" + name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, name + ", Direct Message", StringComparison.OrdinalIgnoreCase));
        }

        private static string Normalize(string value) { return (value ?? "").Trim().Normalize(NormalizationForm.FormC); }

        private static Regex Pattern(string pattern)
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100));
        }
    }
}
