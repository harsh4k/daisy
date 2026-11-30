using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    internal enum DesktopPowerAction { Shutdown, Restart }

    internal interface IDesktopSystem
    {
        int? AdjustVolume(int level, bool relative, CancellationToken stopping);
        bool Mute(bool mute, CancellationToken stopping);
        int? AdjustBrightness(int level, bool relative, CancellationToken stopping);
        bool PowerOff(DesktopPowerAction action, CancellationToken stopping);
    }

    internal sealed class DesktopSystemControls
    {
        private const int ConfirmationMilliseconds = 15000;
        private const int DefaultStep = 10;
        private const string Volume = @"(?:the |my )?(?:(?:laptop |system )?volume|sound|audio|speakers?)";
        private const string Subject = @"(?<subject>" + Volume + @"|(?:the |my )?(?:(?:screen |display |laptop )?brightness))";
        private const string Computer = @"(?:(?:the|my|this) )?(?:(?:windows )?(?:laptop|pc|computer)|windows)";
        private const string ChangeAmount = @"(?:(?: (?<absolute>to)| by) (?<amount>.+))?";
        private static readonly Regex Whitespace = Pattern(@"\s+");
        private static readonly Regex PoliteStart = Pattern(@"\A(?:(?:hey )?oliver[, ]+)?(?:(?:can|could|would) you )?(?:please )?");
        private static readonly Regex PoliteEnd = Pattern(@"(?:,? for me)?(?:,? (?:please|instead))?[.!?]*\z");
        private static readonly Regex ConfirmPower = Pattern(@"\Aconfirm (?<verb>shutdown|shut down|restart|reboot)\z");
        private static readonly Regex CancelPower = Pattern(@"\A(?:cancel|stop) (?:the )?(?:power request|shutdown|shut down|restart|reboot)\z");
        private static readonly Regex RequestPower = Pattern(@"\A(?<verb>restart|reboot|shut ?down|(?:turn|power) off)(?: " +
            Computer + @")?(?: now)?\z");
        private static readonly Regex MuteOutput = Pattern(@"\A(?<verb>mute|unmute)(?: " + Volume + @")?\z");
        private static readonly Regex AbsoluteLevel = Pattern(@"\A(?:set|change|adjust|put) " + Subject + @" (?:to|at) (?<amount>.+)\z");
        private static readonly Regex RelativeLevel = Pattern(@"\A(?<verb>increase|raise|lower|decrease|reduce) " + Subject + ChangeAmount + @"\z");
        private static readonly Regex DirectionFirst = Pattern(@"\Aturn (?<verb>up|down) " + Subject + ChangeAmount + @"\z");
        private static readonly Regex DirectionLast = Pattern(@"\A(?:turn )?" + Subject + @" (?<verb>up|down)" + ChangeAmount + @"\z");
        private static readonly Regex[] Directions = { RelativeLevel, DirectionFirst, DirectionLast };
        private static readonly Regex Screen = Pattern(@"\A(?:make (?:the |my )?(?:screen|display) )?(?<verb>brighter|dimmer|darker)\z");
        private static readonly string[] Units = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine",
            "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen" };
        private static readonly string[] Tens = { "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety" };
        private readonly IDesktopSystem system;
        private readonly Func<long> clock;
        private DesktopPowerAction? pending;
        private long deadline;

        public DesktopSystemControls() : this(new WindowsDesktopSystem(),
            () => (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency))) { }

        internal DesktopSystemControls(IDesktopSystem system, Func<long> clock)
        {
            this.system = system;
            this.clock = clock;
        }

        public void Reset() { pending = null; }

        public VoiceReply Plan(string text)
        {
            var awaiting = clock() < deadline ? pending : null;
            Reset();
            if (string.IsNullOrWhiteSpace(text) || text.Length > 300) return null;
            var clean = PoliteEnd.Replace(PoliteStart.Replace(Whitespace.Replace(text, " ").Trim(), ""), "").Trim();
            var matched = ConfirmPower.Match(clean);
            if (matched.Success)
            {
                var action = Power(matched.Groups["verb"].Value);
                return awaiting == action ? Confirmed(action) : new VoiceReply("There is no matching power request to confirm.");
            }
            if (CancelPower.IsMatch(clean))
                return new VoiceReply(awaiting.HasValue ? "Power request cancelled." : "There is no pending power request.");
            matched = RequestPower.Match(clean);
            if (matched.Success)
            {
                pending = Power(matched.Groups["verb"].Value);
                deadline = clock() + ConfirmationMilliseconds;
                var instruction = pending == DesktopPowerAction.Restart ? "restart" : "shutdown";
                return new VoiceReply("Say the word confirm, followed by " + instruction + ".");
            }
            matched = MuteOutput.Match(clean);
            if (matched.Success)
            {
                bool mute = matched.Groups["verb"].Value.Equals("mute", StringComparison.OrdinalIgnoreCase);
                return new VoiceReply(mute ? "Muting the volume." : null, stopping => system.Mute(mute, stopping)
                    ? (mute ? null : "Volume is unmuted.") : "Windows could not change the output mute setting.");
            }
            matched = AbsoluteLevel.Match(clean);
            if (matched.Success) return LevelReply(matched, relative: false);
            matched = MatchDirection(clean);
            if (matched.Success) return LevelReply(matched, relative: !matched.Groups["absolute"].Success);
            matched = Screen.Match(clean);
            return matched.Success ? ChangeLevel(true, Direction(matched), true) : null;
        }

        private VoiceReply Confirmed(DesktopPowerAction action)
        {
            int requested = 0;
            return new VoiceReply(action == DesktopPowerAction.Restart ? "Restarting." : "Shutting down.", stopping =>
            {
                if (Interlocked.Exchange(ref requested, 1) != 0) return null;
                stopping.ThrowIfCancellationRequested();
                Console.Out.Flush();
                return system.PowerOff(action, stopping) ? null : "Windows didn't accept the power request.";
            }, action == DesktopPowerAction.Restart ? "Restart requested." : "Shutdown requested.");
        }

        private static DesktopPowerAction Power(string verb)
        {
            return verb.StartsWith("re", StringComparison.OrdinalIgnoreCase)
                ? DesktopPowerAction.Restart : DesktopPowerAction.Shutdown;
        }

        private static Match MatchDirection(string clean)
        {
            foreach (var pattern in Directions)
            {
                var match = pattern.Match(clean);
                if (match.Success) return match;
            }
            return Match.Empty;
        }

        private VoiceReply LevelReply(Match matched, bool relative)
        {
            var amount = matched.Groups["amount"];
            int level = DefaultStep;
            if (amount.Success && !TryLevel(amount.Value, out level))
                return new VoiceReply("Choose a level from zero to one hundred percent.");
            if (relative && Direction(matched) < 0) level = -level;
            bool brightness = matched.Groups["subject"].Value.EndsWith("brightness", StringComparison.OrdinalIgnoreCase);
            return ChangeLevel(brightness, level, relative);
        }

        private VoiceReply ChangeLevel(bool brightness, int level, bool relative)
        {
            return new VoiceReply(null, stopping =>
            {
                stopping.ThrowIfCancellationRequested();
                var actual = brightness ? system.AdjustBrightness(level, relative, stopping) : system.AdjustVolume(level, relative, stopping);
                if (!actual.HasValue) return brightness ? "Windows could not adjust this display's brightness." : "Windows could not adjust the output volume.";
                return (brightness ? "Screen brightness" : "Volume") + " is " + actual.Value + " percent.";
            });
        }

        private static int Direction(Match matched)
        {
            switch (matched.Groups["verb"].Value.ToLowerInvariant())
            {
                case "down": case "lower": case "decrease": case "reduce": case "dimmer": case "darker": return -DefaultStep;
                default: return DefaultStep;
            }
        }

        private static bool TryLevel(string text, out int level)
        {
            text = Regex.Replace(text.ToLowerInvariant(), @"\s*(?:percent|per cent|%)\z", "").Trim();
            if (int.TryParse(text, out level)) return level >= 0 && level <= 100;
            switch (text)
            {
                case "half": case "halfway": level = 50; return true;
                case "one hundred": case "a hundred": case "maximum": case "max": case "full": level = 100; return true;
            }
            level = Array.IndexOf(Units, text);
            if (level >= 0) return true;
            var split = text.Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries);
            if (split.Length < 1 || split.Length > 2) return false;
            int tens = Array.IndexOf(Tens, split[0]);
            int units = split.Length == 1 ? 0 : Array.IndexOf(Units, split[1]);
            if (tens < 0 || units < 0 || units > 9) return false;
            level = (tens + 2) * 10 + units;
            return true;
        }

        private static Regex Pattern(string pattern) { return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); }
    }
}
