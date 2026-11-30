using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    public sealed partial class WindowsListener
    {
        // During playback only an explicitly addressed stop can leave this method.
        // Keep the ordinary follow-up recognizer closed until the speaker tail drains.
        private string ListenForAddressedStop(CancellationToken stopping)
        {
            var spoken = activeSpeech;
            if (string.IsNullOrEmpty(spoken)) return null;
            using (var playback = CancellationTokenSource.CreateLinkedTokenSource(stopping))
            using (var watch = new Timer(_ =>
            {
                if (!string.Equals(spoken, activeSpeech, StringComparison.Ordinal))
                    try { playback.Cancel(); } catch (ObjectDisposedException) { }
            }, null, 0, 20))
            {
                try
                {
                    if (!Regex.IsMatch(spoken, @"\boliver\b", RegexOptions.IgnoreCase))
                    {
                        var local = wakeVerifier as LocalWakeVerifier;
                        while (!playback.IsCancellationRequested)
                        {
                            var audio = wakeAudio.ReadCommand(microphone, playback.Token);
                            if (audio == null || playback.IsCancellationRequested) break;
                            var heard = local != null
                                ? local.TranscribeAddressedStop(audio, playback.Token, stopping)
                                : wakeVerifier.Transcribe(audio, stopping);
                            if (Regex.IsMatch(heard ?? "", @"\A(?:hey[, ]+)?oliver[, ]+(?:stop|stop talking|cancel)[.!?]*\z",
                                RegexOptions.IgnoreCase) && spoken == activeSpeech)
                                return "stop that";
                        }
                    }
                    else playback.Token.WaitHandle.WaitOne();
                }
                catch (OperationCanceledException) { stopping.ThrowIfCancellationRequested(); }
                finally
                {
                    if (!stopping.IsCancellationRequested)
                    {
                        stopping.WaitHandle.WaitOne(280);
                        var source = microphone as ICapturedFrameSource;
                        if (source != null) source.DiscardBacklog();
                        wakeAudio.Reset();
                    }
                }
            }
            return null;
        }
    }
}
