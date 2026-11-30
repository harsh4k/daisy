using System.Text.RegularExpressions;

namespace Oliver.Voice
{
    internal static class VoiceDraftFormatting
    {
        public static string Format(string text)
        {
            var plain = Regex.Replace(text, @"[\p{Cc}\s]+", " ").Trim();
            var formatted = Regex.Replace(plain, @"\s*\b(new paragraph|new line|comma|period|question mark|exclamation mark)\b(\s+|$)",
                match =>
                {
                    switch (match.Groups[1].Value.ToLowerInvariant())
                    {
                        case "new paragraph": return "\n\n";
                        case "new line": return "\n";
                        case "comma": return ", ";
                        case "period": return ". ";
                        case "question mark": return "? ";
                        default: return "! ";
                    }
                }, RegexOptions.IgnoreCase);
            formatted = Regex.Replace(formatted, @" +(\r?\n)", "$1").Trim();
            if (formatted.Trim('.', ',', ':', '?', '!', ' ').Length == 0) return "";
            if (formatted.Length <= 2600) return formatted;
            return formatted.Substring(0, char.IsHighSurrogate(formatted[2599]) ? 2599 : 2600);
        }
    }
}

