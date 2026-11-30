using System;
using System.Text.RegularExpressions;

namespace Oliver.Voice
{
    internal static class ExternalVoiceAvailability
    {
        private const string Prefix = @"\A\s*(?:oliver[,.! ]+)?(?:(?:can|could|would) you\s+)?(?:please\s+)?";
        private const string WriteVerb = @"(?:change|edit|update|complete|add|create|mark|move|delete|archive|make (?:a )?changes?)\b";
        private static readonly Regex PhoneAlarm = Pattern(
            @"(?:set|put|add|schedule|create)\b[^.!?]{0,100}\b(?:(?:phone|mobile) alarm\b|alarm\b[^.!?]{0,100}\b(?:on|using|with) (?:my|the) phone\b)");
        private static readonly Regex PhoneCall = Pattern(
            @"(?:call|ring|dial|phone|place a call to)\s+[^.!?]{1,100}\b");
        private static readonly Regex NotionWrite = Pattern(
            @"(?:open notion,? (?:and (?:then )?|then )" + WriteVerb + "|" +
            WriteVerb + @"[^.!?]{0,120}\bnotion\b)");

        public static VoiceReply Plan(string text)
        {
            if (PhoneAlarm.IsMatch(text)) return new VoiceReply("Setting a phone alarm needs a paired phone with alarm access.");
            if (PhoneCall.IsMatch(text)) return new VoiceReply("Calling needs a paired phone with calling enabled.");
            if (NotionWrite.IsMatch(text)) return new VoiceReply("Editing pages needs a Notion connection in Oliver.");
            return null;
        }

        private static Regex Pattern(string body)
        {
            return new Regex(Prefix + body, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100));
        }
    }
}
