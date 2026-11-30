using System;
using System.Diagnostics;
using System.Threading;

namespace Oliver.Voice
{
    internal static class BoundDesktopDrafts
    {
        internal static VerifiedComposer Claude(CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            var ready = VerifiedComposer.Capture("claude");
            if (ready != null) return ready;
            if (!BringForward("Claude"))
                using (Process.Start(new ProcessStartInfo(ComposerSafety.ClaudeNew) { UseShellExecute = true })) { }
            return Wait(() => VerifiedComposer.Capture("claude"), 3200, stopping);
        }

        internal static VerifiedComposer Discord(string recipient, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            var ready = VerifiedComposer.Capture("discord", recipient);
            if (ready != null) return ready;
            if (!BringForward("Discord")) return null;
            if (Wait(() => string.Equals(DesktopWindows.ForegroundProcess(), "discord", StringComparison.OrdinalIgnoreCase)
                    ? "ready" : null, 2500, stopping) == null) return null;
            ready = VerifiedComposer.Capture("discord", recipient);
            if (ready != null) return ready;
            return DiscordQuickSwitch.TryOpen(recipient, stopping)
                ? Wait(() => VerifiedComposer.Capture("discord", recipient), 2200, stopping) : null;
        }

        private static bool BringForward(string label)
        {
            if (DesktopWindows.TryReuse(label.ToLowerInvariant())) return true;
            var app = LocalDesktopApp.Find(label);
            return app != null && app.Launch();
        }

        internal static T Wait<T>(Func<T> read, int milliseconds, CancellationToken stopping) where T : class
        {
            var clock = Stopwatch.StartNew();
            do
            {
                stopping.ThrowIfCancellationRequested();
                var value = read();
                if (value != null) return value;
            } while (clock.ElapsedMilliseconds < milliseconds && !stopping.WaitHandle.WaitOne(100));
            stopping.ThrowIfCancellationRequested();
            return null;
        }
    }
}
