using System;
using System.Text.RegularExpressions;

namespace Oliver.Voice
{
    internal static class ComposerSafety
    {
        internal const string ClaudeNew = "https://claude.ai/new";
        private static readonly Regex ClaudeInput = new Regex(
            @"\A(?:chat input|send (?:a )?message(?: to claude)?|reply to claude|message claude|write a message)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static bool IsClaudePage(string value)
        {
            Uri address;
            if (!Uri.TryCreate(value, UriKind.Absolute, out address) || address.Scheme != Uri.UriSchemeHttps ||
                address.IdnHost != "claude.ai" || !address.IsDefaultPort || address.UserInfo.Length > 0 ||
                address.Query.Length > 0 || address.Fragment.Length > 0) return false;
            Guid conversation;
            return address.AbsolutePath == "/new" || (address.AbsolutePath.StartsWith("/chat/", StringComparison.Ordinal) &&
                Guid.TryParseExact(address.AbsolutePath.Substring(6), "D", out conversation));
        }

        internal static bool IsClaudeComposer(string label, string automationId)
        {
            return ClaudeInput.IsMatch((label ?? "").Trim()) ||
                string.Equals(automationId, "chat-input", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool CanWrite(string currentValue, string text)
        {
            return currentValue != null && currentValue.Trim().Length == 0 && !string.IsNullOrWhiteSpace(text) &&
                text.Length <= 2600 && !Regex.IsMatch(text, @"[\u0000-\u0009\u000B-\u001F\u007F]");
        }

        internal static bool MatchesDraft(string actual, string expected)
        {
            return actual != null && string.Equals(actual.Replace("\r\n", "\n"), expected, StringComparison.Ordinal);
        }
    }
}
