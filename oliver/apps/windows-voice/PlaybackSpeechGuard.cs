using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    public sealed partial class WindowsListener
    {
        private bool WaitForPlaybackQuiet(CancellationToken stopping)
        {
            bool waited = false;
            while (!stopping.IsCancellationRequested && !string.IsNullOrEmpty(activeSpeech))
            {
                waited = true;
                if (stopping.WaitHandle.WaitOne(25)) return false;
            }
            if (stopping.IsCancellationRequested) return false;
            if (waited)
            {
                // Let laptop speaker reverb decay before opening the listening window, then drop all buffered echo.
                if (stopping.WaitHandle.WaitOne(280)) return false;
                DiscardBufferedInput();
            }
            return !stopping.IsCancellationRequested;
        }

        private void NotifyTranscribing()
        {
            var notify = onTranscribing;
            if (notify != null) notify();
        }

        private void NotifyListeningRefresh()
        {
            var notify = onListeningRefresh;
            if (notify != null) notify();
        }

        private bool IsRecentPlayback(string heard)
        {
            var recent = recentSpeech;
            if (string.IsNullOrWhiteSpace(recent)) return false;
            long until = Interlocked.Read(ref recentSpeechUntilTicks);
            if (until > 0 && Stopwatch.GetTimestamp() > until) return false;
            return LooksLikePlayback(heard, recent);
        }

        internal static bool LooksLikePlayback(string heard, string speaking)
        {
            var cleanHeard = Regex.Replace((heard ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
            var cleanReply = Regex.Replace((speaking ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
            if (cleanHeard.Length == 0 || cleanReply.Length == 0) return false;
            if (DesktopChannel.ReplacesPending(heard)) return false;
            if (cleanHeard.Length > 3 && (" " + cleanReply + " ").Contains(" " + cleanHeard + " "))
                return true;
            var heardWords = cleanHeard.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (heardWords.Length < 2) return false;
            var replyWords = new HashSet<string>(cleanReply.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries),
                StringComparer.Ordinal);
            int overlap = 0;
            for (int i = 0; i < heardWords.Length; i++)
                if (replyWords.Contains(heardWords[i])) overlap++;
            return overlap * 100 >= heardWords.Length * 65;
        }
    }
}
